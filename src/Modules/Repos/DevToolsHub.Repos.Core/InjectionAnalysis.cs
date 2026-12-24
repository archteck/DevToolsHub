using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DevToolsHub.Repos.Core;

/// <summary>Decides, for one app, which services are missing and which live too long.</summary>
internal sealed partial class InjectionAnalysis
{
    private readonly EndpointProject _host;
    private readonly IReadOnlyList<EndpointProject> _projects;
    private readonly SourceIndex _index;
    private readonly InjectionSetup _setup;
    private readonly InjectionConsumers _consumers;
    private readonly bool _isWeb;
    private readonly bool _hasSerilog;
    private readonly List<Finding> _findings = [];
    private readonly HashSet<string> _notices = new(StringComparer.Ordinal);

    public InjectionAnalysis(EndpointProject host, IReadOnlyList<EndpointProject> projects, IReadOnlySet<EndpointProject> shared, CancellationToken cancellationToken)
    {
        _host = host;
        _projects = projects;
        _index = new SourceIndex(projects);
        var types = new ServiceTypes(projects, _index);
        _setup = new InjectionSetup(host, projects, _index, types, cancellationToken);
        _consumers = new InjectionConsumers(host, projects, shared, _index, types, _setup, cancellationToken);
        _isWeb = host.IsWeb && !host.IsBrowser;
        _hasSerilog = projects.Any(p => p.HasPackage("Serilog"));
    }

    /// <summary>What was decided about one use of a service.</summary>
    private sealed record Finding(InjectionState State, string Name, string Id, Need Need, Consumer Consumer, string Reason, IReadOnlyList<string> Fixes, IReadOnlyList<Registration> Registrations);

    /// <summary>The answer to "is this there?". <see cref="Lifetimes"/> has more than one when it is registered in more than one way.</summary>
    private sealed record Answer(InjectionState State, string Reason, IReadOnlyList<Registration> Registrations, IReadOnlyList<ServiceLifetimeKind?> Lifetimes)
    {
        public IReadOnlyList<string> Fixes { get; init; } = [];
    }

    /// <summary>Null when the project doesn't use dependency injection.</summary>
    public InjectionApp? Run(bool onlyProblems = false)
    {
        _setup.Run();
        _consumers.Run();
        if (_setup.Registrations.Count == 0 && _consumers.All.Count == 0)
        {
            return null;
        }

        foreach (var consumer in _consumers.All)
        {
            Check(consumer);
        }

        CheckFactories();
        AddNotices();
        return new InjectionApp(_host.Name, _host.Path, [.. Problems(), .. onlyProblems ? [] : Registered()], [.. _notices]);
    }

    // ------------------------------------------------------------ is it there?

    private Answer Find(Need need, Consumer consumer)
    {
        var service = need.Service;
        if (service.Known == "IEnumerable`1" && service.Type is null && service.Arguments.Count == 1)
        {
            // Never missing: with nothing registered it is empty.
            var each = Matching(service.Arguments[0], need.Key);
            return new Answer(InjectionState.Registered, string.Empty, each, [.. each.Select(r => r.Lifetime)]);
        }

        var found = Matching(service, need.Key);
        if (found.Count > 0)
        {
            var lifetimes = found.Select(r => r.Lifetime).Distinct().ToList();
            if (consumer.Ways.All(w => Turns.Cover(found.SelectMany(r => r.Ways), w)))
            {
                return new Answer(InjectionState.Registered, string.Empty, found, lifetimes);
            }

            var when = found.SelectMany(r => r.Ways).Select(Turns.Text).Where(t => t.Length > 0).Distinct().ToList();
            return new Answer(InjectionState.Unknown, $"It is only registered when {string.Join(", or ", when)}, and it is asked for in other cases too", found, lifetimes);
        }

        if (need.Key?.IsUnread == true)
        {
            return Unknown($"The key {need.Key.Text} can't be read from the code");
        }

        var otherKeys = _setup.Registrations.Where(r => r.Service.Answers(service)).ToList();
        if (otherKeys.Exists(r => r.Key?.IsUnread == true) && need.Key is not null)
        {
            return Unknown("It is registered with a key that can't be read from the code", otherKeys);
        }

        if (service.Type is null && need.Key is null && BuiltIn(service, need) is { } builtIn)
        {
            return builtIn;
        }

        if (!service.IsSure)
        {
            return Unknown($"More than one type may be called {service.Name}, and the code doesn't say which one this is");
        }

        // A part of IRepository<T> that depends on the class around it.
        if (service.HasParameter)
        {
            return _setup.Registrations.Exists(r => r.Service.OpenId == service.OpenId) ? new Answer(InjectionState.Registered, string.Empty, [], [null])
                : Unknown($"Which {service.Name} it is depends on the class that uses it");
        }

        if (_setup.Mentions.TryGetValue(service.OpenId, out var mention))
        {
            return Unknown($"{mention}() names it and may register it");
        }

        var unreached = _setup.Unreached(service);
        var doubt = need.Service.Type is null ? null : TypeDoubt(service);
        if (doubt is null && unreached is { IsUsed: true, Method: var maybe })
        {
            doubt = $"{Owner(maybe)}() registers it, and whether the app calls it couldn't be followed";
        }

        if (service.Type is null && !service.IsBasic)
        {
            return External(service);
        }

        if (doubt is not null)
        {
            return Unknown(doubt);
        }

        return Missing(need, consumer, otherKeys, unreached?.Method);
    }

    private static Answer Unknown(string reason, IReadOnlyList<Registration>? registrations = null) => new(InjectionState.Unknown, reason, registrations ?? [], [null]);

    private List<Registration> Matching(ServiceRef service, ServiceKeyRef? key)
    {
        var all = _setup.Registrations.Where(r => r.Service.Answers(service)
            && (key is null ? r.Key is null : r.Key is not null && !key.IsUnread && (r.Key.IsAny || key.IsAny || (!r.Key.IsUnread && r.Key.Text == key.Text)))).ToList();
        // A closed registration goes before an open one.
        return all.Exists(r => !r.Service.IsOpen) && all.Exists(r => r.Service.IsOpen) && all.Exists(r => !r.Service.IsOpen && r.Ways.Any(w => w.Count == 0)) ? [.. all.Where(r => !r.Service.IsOpen)] : all;
    }

    private static string Owner(MethodDeclarationSyntax method) =>
        (method.Parent is TypeDeclarationSyntax { Identifier.ValueText: { Length: > 0 } type } ? type + "." : string.Empty) + method.Identifier.ValueText;

    /// <summary>What .NET has by itself or with one of its Add methods.</summary>
    private Answer? BuiltIn(ServiceRef service, Need need)
    {
        var name = service.Known;
        if (InjectionCatalog.BuiltIn(name, _isWeb, _host.IsBrowser) is { } lifetime)
        {
            if (_setup.HasHost || _host.IsBrowser || InjectionCatalog.IsInContainer(name)
                || (name.StartsWith("IOptions", StringComparison.Ordinal) && (_setup.Has("AddOptions") || _setup.Has("Configure") || _setup.Has("AddLogging") || _setup.Has("AddHttpClient")))
                || (name.StartsWith("ILogger", StringComparison.Ordinal) && (_setup.Has("AddLogging") || _setup.Has("AddHttpClient"))))
            {
                return new Answer(InjectionState.Registered, string.Empty, [], [lifetime]);
            }

            return Unknown($"No host builder (Host.CreateApplicationBuilder, WebApplication.CreateBuilder) was found in the start of {_host.Name}, and that is what registers {service.Name}");
        }

        if (name == "ILogger")
        {
            var isSerilog = _hasSerilog && (UsesSerilog(need) || _setup.Calls.Exists(c => c.Name is "UseSerilog" or "AddSerilog"));
            if (isSerilog)
            {
                return _setup.Has("UseSerilog") || _setup.Has("AddSerilog") ? new Answer(InjectionState.Registered, string.Empty, [], [ServiceLifetimeKind.Singleton]) : Unknown("ILogger of Serilog is registered by UseSerilog() or AddSerilog(), and neither was found");
            }

            return _setup.Doubts.Count > 0 ? Unknown(_setup.Doubts[0]) : new Answer(InjectionState.Missing, "ILogger without a type isn't registered by .NET: only ILogger<T> is", [], [])
            {
                Fixes = [$"Ask for ILogger<{Regex.Match(need.Place.Text, @"^\w+").Value}>"],
            };
        }

        if (InjectionCatalog.Known(name) is not { } known)
        {
            return null;
        }

        var by = _setup.Calls.Where(c => known.Methods.Contains(c.Name)).ToList();
        if (by.Count == 0)
        {
            return null;
        }

        return Turns.Cover(by.SelectMany(c => c.Ways), Turns.Always) ? new Answer(InjectionState.Registered, string.Empty, [], [known.Lifetime])
            : Unknown($"{by[0].Name}() registers it, but only when {string.Join(", or ", by.SelectMany(c => c.Ways).Select(Turns.Text).Where(t => t.Length > 0).Distinct())}");
    }

    private bool UsesSerilog(Need need) =>
        _projects.SelectMany(p => p.Files).FirstOrDefault(f => f.Path == need.Place.File) is { } file && file.Text.Contains("Serilog", StringComparison.Ordinal);

    private static bool IsArray(ServiceRef service) => service.Name.EndsWith("[]", StringComparison.Ordinal);

    /// <summary>A type of .NET or a package that nothing registers in a way this app knows.</summary>
    private Answer External(ServiceRef service)
    {
        var known = InjectionCatalog.Known(service.Known);
        var by = _setup.Doubts.Concat(_setup.Packages.Distinct().Take(3).Select(p => $"{p} may register it: it comes from a package")).ToList();
        if ((known is not null || IsArray(service) || InjectionCatalog.IsWebOnly(service.Known) || service.Known is "IDbContextFactory`1" or "DbContextOptions`1") && by.Count == 0 && !HasUnread
            && known?.Methods.Any(IsInOtherBuild) != true)
        {
            var method = known is { Methods: [var add, ..] } ? add : null;
            return new Answer(InjectionState.Missing, known is null ? InjectionCatalog.IsWebOnly(service.Known) ? $"{service.Name} only exists in a web app, and {_host.Name} isn't one" : "Nothing in the start of the app registers it"
                : method is null || service.Known == "TimeProvider" ? "Nothing in the start of the app registers it, and .NET doesn't by itself" : $"{method}() registers it, and the start of the app doesn't call it", [], [])
            {
                Fixes = service.Known switch
                {
                    "IConfigurationRoot" => ["Ask for IConfiguration"],
                    "List`1" or "IList`1" or "ICollection`1" or "IReadOnlyList`1" or "IReadOnlyCollection`1" => [$"Ask for IEnumerable<{service.Arguments[0].Name}>: it gives every one that is registered"],
                    "Lazy`1" or "Func`1" => [$"Register a factory for it, or ask for {service.Arguments[0].Name}"],
                    "TimeProvider" => ["services.AddSingleton(TimeProvider.System);"],
                    "IWebHostEnvironment" => ["Ask for IHostEnvironment"],
                    "IActionContextAccessor" => ["services.AddSingleton<IActionContextAccessor, ActionContextAccessor>();"],
                    "IDbContextFactory`1" => [$"services.AddDbContextFactory<{service.Arguments[0].Name}>(...);"],
                    _ when IsArray(service) => [$"Ask for IEnumerable<{service.Name[..^2]}>: it gives every one that is registered"],
                    _ => method is null ? [] : [$"services.{method}();"],
                },
            };
        }

        return Unknown(by is [var first, ..] ? first : $"{service.Name} comes from .NET or a package, and so may its registration: no line of this code registers it");
    }

    private bool HasUnread => _projects.Any(p => p.Notices.Exists(n => n.Contains("isn't read", StringComparison.Ordinal))) || _projects.SelectMany(p => p.Files).Any(f => f.Error is not null);

    [GeneratedRegex("Inject|Regist|Service|Scoped|Singleton|Transient|Export|Component|Dependency")]
    private static partial Regex RegisteringPattern { get; }

    private List<SourceType>? _classes;

    private List<SourceType> Implementations(ServiceRef service)
    {
        _classes ??= [.. _index.TypeNames.ToList().SelectMany(_index.All).Where(t => t.Declarations[0] is not InterfaceDeclarationSyntax && !t.Has(SyntaxKind.AbstractKeyword) && !t.Has(SyntaxKind.StaticKeyword))];
        return service.Type is not { } type ? [] : [.. _classes.Where(c => c.Declarations[0] != type.Declarations[0] && _index.Bases(c, out _, out _).Skip(1).Any(b => b.Declarations[0] == type.Declarations[0]))];
    }

    /// <summary>Why a type of the solution may be registered without a line that says so.</summary>
    private string? TypeDoubt(ServiceRef service)
    {
        if (_setup.Doubts.Count > 0)
        {
            return _setup.Doubts[0];
        }

        foreach (var type in Implementations(service).Append(service.Type!))
        {
            if (type.Attributes.Select(AuthReader.Name).FirstOrDefault(a => RegisteringPattern.IsMatch(a) && a is not ("ServiceContract" or "ServiceBehavior")) is { } attribute)
            {
                return $"{type.Name} has [{attribute}], which may register it";
            }

            if (_setup.Mentions.TryGetValue(ServiceTypes.Of(type).OpenId, out var mention))
            {
                return $"{mention}() names {type.Name}, and may register it";
            }

            // MediatR, AutoMapper and FluentValidation register their own kinds of class by themselves.
            _index.Bases(type, out var isAmbiguous, out var outside);
            if (isAmbiguous)
            {
                return $"A base of {type.Name} has the name of more than one type";
            }

            if (_setup.Calls.FirstOrDefault(c => InjectionCatalog.IsOwnScanner(c.Name) && c.Name is not ("AddSwaggerGen" or "AddOpenApi" or "AddUserSecrets")) is { } scanner && outside.FirstOrDefault(o => o is not ("IDisposable" or "IAsyncDisposable" or "IEquatable" or "object")) is { } other)
            {
                return $"{scanner.Name}() registers classes it finds, and {type.Name} is a {other}";
            }
        }

        if (IsInOtherBuild(service.Type!.Name))
        {
            return $"{service.Name} is named inside an #if that a Release build leaves out";
        }

        if (HasUnread)
        {
            return "Some of the code couldn't be read, and it may be registered there";
        }

        return Generated is { } method ? $"{method}() is written by a source generator, and may register it" : null;
    }

    private List<string>? _leftOut;

    /// <summary>Code under #if that isn't read has the name.</summary>
    private bool IsInOtherBuild(string name)
    {
        _leftOut ??= [.. _projects.SelectMany(p => p.Files).Where(f => f.IsCode && ConditionalPattern.IsMatch(f.Text))
            .SelectMany(f => f.Root.DescendantTrivia()).Where(t => t.IsKind(SyntaxKind.DisabledTextTrivia)).Select(t => t.ToString())];
        return _leftOut.Exists(t => Regex.IsMatch(t, $@"\b{Regex.Escape(name)}\b"));
    }

    private string? _generated;

    /// <summary>A partial method without a body that takes the services: a source generator fills it.</summary>
    private string? Generated
    {
        get
        {
            _generated ??= _projects.SelectMany(p => p.Files).Where(f => f.IsCode && f.Text.Contains("partial", StringComparison.Ordinal) && f.Text.Contains("IServiceCollection", StringComparison.Ordinal))
                .SelectMany(f => f.Root.DescendantNodes().OfType<MethodDeclarationSyntax>())
                .FirstOrDefault(m => m.Modifiers.Any(SyntaxKind.PartialKeyword) && m.Body is null && m.ExpressionBody is null)?.Identifier.ValueText ?? string.Empty;
            return _generated.Length > 0 ? _generated : null;
        }
    }

    private Answer Missing(Need need, Consumer consumer, List<Registration> otherKeys, MethodDeclarationSyntax? unreached)
    {
        var service = need.Service;
        if (service.IsBasic)
        {
            return new Answer(InjectionState.Missing, $"The container can't give a {service.Name}: nothing registers one", [], [])
            {
                Fixes = [$"Register {consumer.Name} with a factory that gives it the value, or ask for IOptions<T>"],
            };
        }

        var fixes = new List<string>();
        var reason = "Nothing in the app registers it";
        var lifetime = "Scoped";
        if (unreached is not null)
        {
            reason = $"{Owner(unreached)}() registers it, but nothing calls it";
            fixes.Add($"Call {unreached.Identifier.ValueText}() in the start of the app");
            return new Answer(InjectionState.Missing, reason, [], []) { Fixes = fixes };
        }

        if (otherKeys.Count > 0)
        {
            var keys = string.Join(", ", otherKeys.Where(r => r.Key is not null).Select(r => $"\"{r.Key!.Text}\"").Distinct());
            reason = need.Key is null ? $"It is only registered with a key ({keys}), and this asks for it without one"
                : keys.Length == 0 ? $"It is registered without a key, and this asks for the key \"{need.Key.Text}\"" : $"It is registered with other keys ({keys}), not with \"{need.Key.Text}\"";
            fixes.Add(need.Key is null ? $"Ask for it with [FromKeyedServices({otherKeys.Where(r => r.Key is not null).Select(r => $"\"{r.Key!.Text}\"").FirstOrDefault()})]" : $"Register it with the key \"{need.Key.Text}\"");
            return new Answer(InjectionState.Missing, reason, otherKeys, []) { Fixes = fixes };
        }

        if (_setup.Calls.Exists(c => c.Name is "Configure" or "AddOptions" or "AddOptionsWithValidateOnStart" && c.Call.Expression.DescendantNodes().OfType<GenericNameSyntax>().LastOrDefault()?.TypeArgumentList.Arguments[0] is { } options
                && SourceIndex.SimpleName(options) == service.Type!.Name))
        {
            return new Answer(InjectionState.Missing, "It is set up as options, and those are only given as IOptions<T>", [], []) { Fixes = [$"Ask for IOptions<{service.Name}>"] };
        }

        var implementations = service.Type?.Declarations[0] is InterfaceDeclarationSyntax || service.Type?.Has(SyntaxKind.AbstractKeyword) == true ? Implementations(service) : [];
        foreach (var implementation in implementations.Take(3))
        {
            var own = _setup.Registrations.Where(r => r.Service.Type?.Declarations[0] == implementation.Declarations[0] || r.Implementation?.Type?.Declarations[0] == implementation.Declarations[0]).ToList();
            if (own.Count > 0)
            {
                reason = $"{implementation.Name} implements it, but is only registered as {own[0].Service.Name}";
                lifetime = own[0].Lifetime?.ToString() ?? lifetime;
            }

            fixes.Add($"services.Add{(need.Key is null ? string.Empty : "Keyed")}{lifetime}<{service.Name}, {implementation.Name}>({(need.Key is null ? string.Empty : $"\"{need.Key.Text}\"")});");
        }

        if (service.Type?.Declarations[0] is InterfaceDeclarationSyntax && implementations.Count == 0)
        {
            reason += ", and no class of this code implements it";
        }
        else if (fixes.Count == 0 && _setup.Registrations.Find(r => r.Key is null && r.Service.Id != service.Id && r.Implementation?.Id == service.Id) is { } other)
        {
            reason = $"It is only registered as {other.Service.Name}";
            fixes.Add($"Ask for {other.Service.Name}");
        }
        else if (fixes.Count == 0 && service.Type is not null)
        {
            fixes.Add($"services.Add{lifetime}<{service.Name}>();");
        }

        return new Answer(InjectionState.Missing, reason, [], []) { Fixes = fixes };
    }

    // ------------------------------------------------------------ one consumer at a time

    private void Check(Consumer consumer)
    {
        // The container takes the constructor with the most parameters it can fill.
        var answers = consumer.Constructors.Select(c => c.Select(n => (Need: n, Answer: Find(n, consumer))).ToList()).ToList();
        var chosen = answers.OrderBy(a => a.Any(x => !x.Need.IsOptional && x.Answer.State == InjectionState.Missing) ? 2 : a.Any(x => !x.Need.IsOptional && x.Answer.State == InjectionState.Unknown) ? 1 : 0)
            .ThenByDescending(a => a.Count).FirstOrDefault() ?? [];
        foreach (var (need, answer) in chosen.Concat(consumer.Needs.Select(n => (Need: n, Answer: Find(n, consumer)))))
        {
            if (answer.State != InjectionState.Registered)
            {
                if (!need.IsOptional)
                {
                    var isUnsure = consumer.Doubt is not null && answer.State == InjectionState.Missing;
                    Add(isUnsure ? InjectionState.Unknown : answer.State, need, consumer, isUnsure ? consumer.Doubt! : answer.Reason, answer.Fixes, answer.Registrations);
                }

                continue;
            }

            // Everything is made by one container in the browser: there scoped is the same as singleton.
            if (consumer.Lifetime == ServiceLifetimeKind.Singleton && need.IsKept && !_host.IsBrowser && Scoped(need, consumer, answer, []) is { } way)
            {
                AddLifetime(need, consumer, way);
            }
        }
    }

    /// <summary>How a scoped service gets to who keeps it: itself, or through transient ones. Null when it doesn't.</summary>
    private sealed record Way(IReadOnlyList<ServiceRef> Path, bool IsSure, IReadOnlyList<Registration> Registrations);

    private Way? Scoped(Need need, Consumer consumer, Answer answer, IReadOnlyList<ServiceRef> path)
    {
        List<ServiceRef> here = [.. path, need.Service];
        if (answer.Lifetimes.Contains(ServiceLifetimeKind.Scoped))
        {
            // A list has all of them: one that is scoped is enough.
            var isSure = need.Service.Known == "IEnumerable`1" ? answer.Registrations.Any(r => r.Lifetime == ServiceLifetimeKind.Scoped && consumer.Ways.All(w => Turns.Cover(r.Ways, w)))
                : answer.State == InjectionState.Registered && answer.Lifetimes.All(l => l == ServiceLifetimeKind.Scoped);
            return new Way(here, isSure, answer.Registrations);
        }

        if (here.Count > 8)
        {
            return null;
        }

        // A transient service is made with what it asks for, and lives with who asked for it.
        foreach (var registration in answer.Registrations.Where(r => r.Lifetime == ServiceLifetimeKind.Transient))
        {
            var (constructors, needs) = _consumers.Of(registration);
            foreach (var inner in (constructors.OrderByDescending(c => c.Count).FirstOrDefault() ?? []).Concat(needs).Where(n => n.IsKept && here.TrueForAll(h => h.Id != n.Service.Id)))
            {
                if (Find(inner, consumer) is var next && next.State != InjectionState.Missing && Scoped(inner, consumer, next, here) is { } way)
                {
                    return way with { IsSure = way.IsSure && answer.Registrations.Count == 1 && constructors.Count <= 1 };
                }
            }
        }

        return null;
    }

    private void AddLifetime(Need need, Consumer consumer, Way way)
    {
        var scoped = way.Path[^1];
        var through = way.Path.Count > 1 ? $", through {string.Join(" and ", way.Path.SkipLast(1).Select(p => p.Name))}" : string.Empty;
        var who = consumer.IsRoot ? "The start of the app asks the root container for" : consumer.IsMiddleware ? $"{consumer.Name} is made once, when the app starts, and keeps" : $"{consumer.Name} is a singleton and keeps";
        List<string> reasons = [$"{who} {scoped.Name}, which is scoped{through}"];
        var fixes = new List<string>();
        if (consumer.IsMiddleware)
        {
            fixes.Add($"Ask for {need.Service.Name} in InvokeAsync(HttpContext context, {need.Service.Name} ...) and not in the constructor");
        }
        else if (scoped.Known == "IOptionsSnapshot`1")
        {
            fixes.Add($"Ask for IOptionsMonitor<{scoped.Arguments[0].Name}>, which also sees changes");
        }
        else
        {
            fixes.Add(consumer.IsRoot ? $"using var scope = app.Services.CreateScope(); and then scope.ServiceProvider.GetRequiredService<{need.Service.Name}>()"
                : $"Ask for IServiceScopeFactory, and for each piece of work: using var scope = scopeFactory.CreateScope(); and then scope.ServiceProvider.GetRequiredService<{need.Service.Name}>()");
            if (way.Path.Count == 1 && _setup.Registrations.Exists(r => r.IsImplied && r.Service.Id == ServiceRef.Generic("DbContextOptions", scoped).Id))
            {
                fixes.Add($"Or register it with AddDbContextFactory and ask for IDbContextFactory<{scoped.Name}>");
            }
        }

        if (!way.IsSure)
        {
            reasons[0] += ". It is registered in more than one way, and which one counts isn't sure";
        }

        _findings.Add(new Finding(way.IsSure ? InjectionState.Lifetime : InjectionState.Unknown, consumer.IsRoot ? scoped.Name : $"{consumer.Name} → {scoped.Name}", $"{consumer.Name}→{scoped.Id}", need, consumer, reasons[0], fixes, way.Registrations));
    }

    private void Add(InjectionState state, Need need, Consumer consumer, string reason, IReadOnlyList<string> fixes, IReadOnlyList<Registration> registrations) =>
        _findings.Add(new Finding(state, Name(need.Service, need.Key), need.Service.Id + "|" + need.Key?.Text, need, consumer, reason, fixes, registrations));

    private static string Name(ServiceRef service, ServiceKeyRef? key) => key is null ? service.Name : $"{service.Name} [{key.Text}]";

    /// <summary>AddDbContext and then AddDbContextFactory for the same context: the factory is a singleton and its options are scoped.</summary>
    private void CheckFactories()
    {
        foreach (var factory in _setup.Registrations.Where(r => r.Service.Known == "IDbContextFactory`1" && r.Lifetime == ServiceLifetimeKind.Singleton).ToList())
        {
            var options = _setup.Registrations.Where(r => r.Service.Id == ServiceRef.Generic("DbContextOptions", factory.Service.Arguments[0]).Id).ToList();
            // The first one stays, and only in the same piece of code is it known which one that is.
            if (options.Find(o => o.Lifetime == ServiceLifetimeKind.Scoped && o.Call.SyntaxTree == factory.Call.SyntaxTree && o.Call.SpanStart < factory.Call.SpanStart
                    && o.Call.FirstAncestorOrSelf<BaseMethodDeclarationSyntax>() == factory.Call.FirstAncestorOrSelf<BaseMethodDeclarationSyntax>()) is { } first && first.Ways.Any(w => w.Count == 0))
            {
                var place = InjectionConsumers.Place(factory.Service.Name, factory.Call);
                var need = new Need(options[0].Service, null, false, true, place);
                var consumer = new Consumer(factory.Service.Name, ServiceLifetimeKind.Singleton, [], [need], factory.Ways, place);
                _findings.Add(new Finding(InjectionState.Lifetime, $"{factory.Service.Name} → {options[0].Service.Name}", factory.Service.Id, need, consumer,
                    "The factory is a singleton, and the options it uses are scoped because AddDbContext comes first",
                    [$"Leave out AddDbContext<{factory.Service.Arguments[0].Name}>: AddDbContextFactory also registers the context", "Or give AddDbContext optionsLifetime: ServiceLifetime.Singleton"], [first]));
            }
        }
    }

    // ------------------------------------------------------------ the lists

    private IEnumerable<InjectedService> Problems() => _findings.GroupBy(f => (f.State, f.Id)).Select(g => new InjectedService(
            g.Key.State, g.First().Name, LifetimeText(g.SelectMany(f => f.Registrations)), [.. g.Select(f => f.Reason).Distinct()], [.. g.SelectMany(f => f.Fixes).Distinct()],
            [.. g.Select(f => f.Need.Place).Distinct()], [.. g.SelectMany(f => f.Registrations).Select(RegisteredAt).Distinct()]))
        .OrderBy(s => s.State).ThenBy(s => s.Service, StringComparer.OrdinalIgnoreCase);

    private IEnumerable<InjectedService> Registered()
    {
        var problems = _findings.Where(f => f.State is InjectionState.Missing or InjectionState.Unknown).Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        var uses = _consumers.All.SelectMany(c => c.Constructors.SelectMany(n => n).Concat(c.Needs)).ToList();
        return _setup.Registrations.Where(r => !r.IsImplied && (!r.RunsAlone || r.Implementation is not null)).GroupBy(r => (r.RunsAlone ? r.Implementation! : r.Service).Id + "|" + r.Key?.Text)
            .Where(g => !problems.Contains(g.Key))
            .Select(g =>
            {
                var first = g.First();
                var service = first.RunsAlone ? first.Implementation! : first.Service;
                var ways = g.SelectMany(r => r.Ways).ToList();
                var made = g.Where(r => r.Implementation is not null && r.Implementation.Id != service.Id).Select(r => r.Implementation!.Name).Distinct().ToList();
                var reasons = new List<string>
                {
                    first.RunsAlone ? $"Runs by itself, as {first.Service.Name}." : made.Count > 0 ? $"Made by {string.Join(", ", made)}." : g.Any(r => r.Factory is not null) ? "Made by a factory or given as an object."
                        : g.All(r => r.Implementation is null) ? $"Comes with {SourceIndex.SimpleName((first.Call as InvocationExpressionSyntax)?.Expression)}()." : "Made as itself.",
                };
                if (!Turns.Cover(ways, Turns.Always))
                {
                    reasons.Add($"Only when {string.Join(", or ", ways.Select(Turns.Text).Distinct())}.");
                }

                return new InjectedService(InjectionState.Registered, Name(service, first.Key), LifetimeText(g), reasons, [],
                    [.. uses.Where(n => (n.Key is null) == (first.Key is null) && (n.Key is null || n.Key.Text == first.Key!.Text) && (first.Service.Answers(n.Service) || n.Service is { Known: "IEnumerable`1", Arguments: [var each] } && first.Service.Answers(each))).Select(n => n.Place).Distinct()],
                    [.. g.Select(RegisteredAt).Distinct()]);
            })
            .OrderBy(s => s.Service, StringComparer.OrdinalIgnoreCase);
    }

    private static string LifetimeText(IEnumerable<Registration> registrations) => string.Join(", ", registrations.Select(r => r.Lifetime?.ToString() ?? "?").Distinct());

    private static InjectionPlace RegisteredAt(Registration registration)
    {
        var name = registration.Call is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name: var method } } ? method.ToString() : AuthReader.Flat(registration.Call.ToString());
        return InjectionConsumers.Place(name, registration.Call);
    }

    private void AddNotices()
    {
        foreach (var doubt in _setup.Doubts.Distinct().Take(5))
        {
            _notices.Add($"{doubt}: a service of this code with no registration shows as can't tell.");
        }

        if (_setup.Packages.Count > 0)
        {
            var names = _setup.Packages.Distinct().ToList();
            _notices.Add($"What these calls register isn't known: {string.Join(", ", names.Take(12))}{(names.Count > 12 ? $" and {names.Count - 12} more" : string.Empty)}.");
        }

        if (_host.IsBrowser)
        {
            _notices.Add("It runs in the browser, with one container for all of it: a scoped service lives as long as a singleton there, so lifetimes aren't checked.");
        }

        foreach (var notice in _projects.SelectMany(p => p.Notices))
        {
            _notices.Add(notice);
        }

        foreach (var file in _projects.SelectMany(p => p.Files))
        {
            if (file.Error is { } error)
            {
                _notices.Add($"{file.Name} couldn't be read well ({error}): what it registers or asks for may be missing.");
            }
            else if (file.IsParsed && ConditionalPattern.IsMatch(file.Text))
            {
                _notices.Add($"{file.Name} has #if code: it is read as in a Release build.");
            }
        }
    }

    [GeneratedRegex(@"^\s*#\s*(?:el)?if\b", RegexOptions.Multiline)]
    private static partial Regex ConditionalPattern { get; }
}
