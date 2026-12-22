using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DevToolsHub.Repos.Core;

/// <summary>A key of a keyed service: its text, or <see cref="IsUnread"/> when the code doesn't say it.</summary>
internal sealed record ServiceKeyRef(string Text, bool IsUnread = false, bool IsAny = false);

/// <summary>A service the start of an app registers.</summary>
/// <param name="Lifetime">Null when it can't be read.</param>
/// <param name="Implementation">The class behind it, when the container makes it; null with a factory or an instance.</param>
internal sealed record Registration(ServiceRef Service, ServiceLifetimeKind? Lifetime, ServiceRef? Implementation, SyntaxNode Call, IReadOnlyList<IReadOnlyList<Turn>> Ways)
{
    public ServiceKeyRef? Key { get; init; }

    public ExpressionSyntax? Factory { get; init; }

    /// <summary>What it is given besides services: the HttpClient of a typed client.</summary>
    public string? Given { get; init; }

    /// <summary>For DbContextOptions, which come with a context: nobody wrote them.</summary>
    public bool IsImplied { get; init; }

    /// <summary>It runs by itself (a hosted service): nobody has to ask for it.</summary>
    public bool RunsAlone { get; init; }
}

/// <summary>A call in the start of the app, and when it runs.</summary>
internal sealed record SetupCall(string Name, InvocationExpressionSyntax Call, IReadOnlyList<IReadOnlyList<Turn>> Ways);

/// <summary>
/// Follows the start of an app (Program.cs or Startup, and the methods they call) to the services it registers.
/// Methods are followed by name: one that may run counts, so that a service is never said to be missing because of
/// a call that is hard to read.
/// </summary>
internal sealed partial class InjectionSetup
{
    private const int MaxWays = 12;

    private static readonly HashSet<string> s_setupTypes = new(StringComparer.Ordinal)
    {
        "IServiceCollection", "ServiceCollection", "WebApplicationBuilder", "IHostApplicationBuilder", "HostApplicationBuilder", "IMvcBuilder", "IMvcCoreBuilder", "IHostBuilder", "IWebHostBuilder",
        "WebAssemblyHostBuilder", "IApplicationBuilder", "WebApplication", "IHost", "IEndpointRouteBuilder", "RouteGroupBuilder", "RouteHandlerBuilder", "HostBuilderContext", "WebHostBuilderContext",
        "IHttpClientBuilder", "IServiceProvider", "IRazorComponentsBuilder", "AuthenticationBuilder", "MvcOptions", "IHealthChecksBuilder",
    };

    private readonly EndpointProject _host;
    private readonly SourceIndex _index;
    private readonly ServiceTypes _types;
    private readonly CancellationToken _cancellationToken;
    private readonly List<SourceFile> _files;
    private readonly Dictionary<string, List<MethodDeclarationSyntax>> _methods = new(StringComparer.Ordinal);
    private readonly Dictionary<SyntaxNode, List<IReadOnlyList<Turn>>> _reached = [];
    private readonly Queue<SyntaxNode> _pending = new();

    [GeneratedRegex(@"ServiceCollection|ApplicationBuilder|HostBuilder|ServiceDescriptor|UseStartup|ServiceProvider|\bAdd(?:Keyed)?(?:Singleton|Scoped|Transient)|IEndpointRouteBuilder|RouteGroupBuilder|WebApplication|IMvc(?:Core)?Builder|\bIHost\b|IHttpClientBuilder|\bHost\.Create")]
    private static partial Regex WantedPattern { get; }

    /// <summary>What a list of services, or a builder around one, is usually called.</summary>
    [GeneratedRegex(@"services\b|builder\b|collection\b|^sc$|^svc$|^host$", RegexOptions.IgnoreCase)]
    private static partial Regex ReceiverPattern { get; }

    [GeneratedRegex(@"\bAssembl(?:y|ies)\b|GetTypes\(|GetExportedTypes|DefinedTypes|FromAssembl|AssemblyOf|AssemblyContaining")]
    private static partial Regex AssemblyPattern { get; }

    [GeneratedRegex("^(?<try>Try)?Add(?<keyed>Keyed)?(?<lifetime>Singleton|Scoped|Transient)$")]
    private static partial Regex CorePattern { get; }

    [GeneratedRegex("^Add(?:Pooled)?\\w*DbContext(?:Pool|Factory)?$")]
    private static partial Regex ContextPattern { get; }

    public InjectionSetup(EndpointProject host, IReadOnlyList<EndpointProject> projects, SourceIndex index, ServiceTypes types, CancellationToken cancellationToken)
    {
        _host = host;
        _index = index;
        _types = types;
        _cancellationToken = cancellationToken;
        _files = [.. projects.SelectMany(p => p.Files).Where(f => f.IsCode && WantedPattern.IsMatch(f.Text))];
        foreach (var method in _files.SelectMany(f => f.Root.DescendantNodes(n => n is not StatementSyntax)).OfType<MethodDeclarationSyntax>())
        {
            if (!_methods.TryGetValue(method.Identifier.ValueText, out var same))
            {
                _methods[method.Identifier.ValueText] = same = [];
            }

            same.Add(method);
        }
    }

    public List<Registration> Registrations { get; } = [];

    /// <summary>Every call the start makes to .NET or a package, by name.</summary>
    public List<SetupCall> Calls { get; } = [];

    /// <summary>Why a service of the solution may be registered without a line that names it.</summary>
    public List<string> Doubts { get; } = [];

    /// <summary>Calls of packages that may register services of .NET or of packages.</summary>
    public List<string> Packages { get; } = [];

    public bool HasHost { get; private set; }

    /// <summary>The code that runs at the start.</summary>
    public IEnumerable<SyntaxNode> Reached => _reached.Keys;

    public IReadOnlyList<IReadOnlyList<Turn>> WaysTo(SyntaxNode node)
    {
        var body = node.AncestorsAndSelf().FirstOrDefault(_reached.ContainsKey);
        return body is null ? [Turns.Always] : Ways(node, body);
    }

    public bool Has(string method) => Calls.Exists(c => c.Name == method);

    public void Run()
    {
        foreach (var file in _files.Where(f => f.Project == _host).ToList())
        {
            if (file.Root.Members.OfType<GlobalStatementSyntax>().Any())
            {
                Reach(file.Root, [Turns.Always]);
            }
            else if (EndpointProject.Main(file) is { } main)
            {
                Reach(main, [Turns.Always]);
            }
        }

        while (_pending.TryDequeue(out var body))
        {
            _cancellationToken.ThrowIfCancellationRequested();
            Follow(body);
        }

        // The ways to a method are only all known now.
        foreach (var body in _reached.Keys.ToList())
        {
            _cancellationToken.ThrowIfCancellationRequested();
            foreach (var node in Nodes(body))
            {
                Read(node, body, Registrations, true);
            }
        }

        HasHost = _reached.Keys.Any(b => Nodes(b).OfType<InvocationExpressionSyntax>().Any(c => HostPattern.IsMatch(SourceIndex.SimpleName(c.Expression)))
            || Nodes(b).OfType<BaseObjectCreationExpressionSyntax>().Any(o => o is ObjectCreationExpressionSyntax { Type: var type } && SourceIndex.SimpleName(type) is "HostBuilder" or "WebHostBuilder"));
    }

    [GeneratedRegex("^Create(?:Default|Slim|Empty|Application|EmptyApplication)?(?:Host|WebHost)?(?:Builder)?$")]
    private static partial Regex HostPattern { get; }

    // ------------------------------------------------------------ which code runs

    private void Reach(SyntaxNode body, IReadOnlyList<IReadOnlyList<Turn>> ways)
    {
        if (!_reached.TryGetValue(body, out var known))
        {
            _reached[body] = known = [];
        }
        else if (known.Exists(w => w.Count == 0) || known.Count >= MaxWays)
        {
            return;
        }

        var before = known.Count;
        foreach (var way in ways)
        {
            if (way.Count == 0)
            {
                known.Clear();
                known.Add(way);
                break;
            }

            if (known.Count < MaxWays && !known.Exists(k => k.SequenceEqual(way)))
            {
                known.Add(way);
            }
        }

        if (before == 0 || known.Count != before || known[0].Count == 0)
        {
            _pending.Enqueue(body);
        }
    }

    /// <summary>The nodes that run with a body: local functions run when they are called, and methods are apart.</summary>
    private static IEnumerable<SyntaxNode> Nodes(SyntaxNode body) => body.DescendantNodes(n => n == body || n is not (LocalFunctionStatementSyntax or TypeDeclarationSyntax));

    private List<IReadOnlyList<Turn>> Ways(SyntaxNode node, SyntaxNode body)
    {
        var own = Turns.Of(node, body);
        return own.Count == 0 ? _reached[body] : [.. _reached[body].Select(w => (IReadOnlyList<Turn>)[.. w, .. own])];
    }

    private void Follow(SyntaxNode body)
    {
        foreach (var node in Nodes(body))
        {
            if (node is InvocationExpressionSyntax call)
            {
                foreach (var target in Targets(call))
                {
                    Reach(target, Ways(call, body));
                }

                if (SourceIndex.SimpleName(call.Expression) == "UseStartup" && StartupType(call) is { } startup)
                {
                    foreach (var method in _index.All(startup).SelectMany(t => t.Methods).Where(m => m.Identifier.ValueText.StartsWith("Configure", StringComparison.Ordinal)))
                    {
                        Reach(method, Ways(call, body));
                    }
                }
            }
            else if (node is IdentifierNameSyntax or MemberAccessExpressionSyntax && node.Parent is ArgumentSyntax && SourceIndex.SimpleName(node) is var name && _methods.TryGetValue(name, out var same))
            {
                // ConfigureServices(RegisterAll): a method given to another.
                foreach (var method in same.Where(m => node is IdentifierNameSyntax ? m.Parent == node.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault() : IsOf(m, ((MemberAccessExpressionSyntax)node).Expression)))
                {
                    Reach(method, Ways(node, body));
                }
            }
            else if (node is IdentifierNameSyntax { Parent: ArgumentSyntax } given && LocalFunction(given, given.Identifier.ValueText) is { } function)
            {
                Reach(function, Ways(node, body));
            }
        }
    }

    private static string? StartupType(InvocationExpressionSyntax call) =>
        ((call.Expression as MemberAccessExpressionSyntax)?.Name as GenericNameSyntax)?.TypeArgumentList.Arguments[0] is { } type ? SourceIndex.SimpleName(type)
        : call.ArgumentList.DescendantNodes().OfType<TypeOfExpressionSyntax>().FirstOrDefault() is { } of ? SourceIndex.SimpleName(of.Type) : null;

    private static LocalFunctionStatementSyntax? LocalFunction(SyntaxNode at, string name) => at.Ancestors().SelectMany(a => a switch
    {
        BlockSyntax block => block.Statements.OfType<LocalFunctionStatementSyntax>(),
        CompilationUnitSyntax unit => unit.Members.OfType<GlobalStatementSyntax>().Select(g => g.Statement).OfType<LocalFunctionStatementSyntax>(),
        _ => [],
    }).FirstOrDefault(f => f.Identifier.ValueText == name);

    private bool IsOf(MethodDeclarationSyntax method, ExpressionSyntax target) =>
        method.Parent is TypeDeclarationSyntax type && type.Identifier.ValueText == SourceIndex.SimpleName(target) && _index.All(type.Identifier.ValueText).Count > 0;

    /// <summary>The methods of the solution a call may run: only the ones that can register something, or lead to one that does.</summary>
    internal List<SyntaxNode> Targets(InvocationExpressionSyntax call)
    {
        var name = SourceIndex.SimpleName(call.Expression is MemberBindingExpressionSyntax binding ? binding.Name : call.Expression);
        var target = (call.Expression as MemberAccessExpressionSyntax)?.Expression;
        if (target is null && LocalFunction(call, name) is { } function)
        {
            return [function];
        }

        if (!_methods.TryGetValue(name, out var same))
        {
            return [];
        }

        var count = call.ArgumentList.Arguments.Count;
        if (target is null or ThisExpressionSyntax or BaseExpressionSyntax && call.Expression is not MemberBindingExpressionSyntax)
        {
            var owner = call.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
            var family = owner is null ? [] : _index.All(owner.Identifier.ValueText).Where(t => t.Declarations.Contains(owner)).SelectMany(t => _index.Bases(t, out _, out _)).SelectMany(t => t.Declarations).ToHashSet();
            // An abstract method of a base runs the one of whoever derives from it.
            var own = same.Where(m => m.Parent is TypeDeclarationSyntax parent && family.Contains(parent) && Fits(m, count)).ToList();
            return own.Exists(HasBody) && !own.Exists(m => m.Modifiers.Any(SyntaxKind.VirtualKeyword) || m.Modifiers.Any(SyntaxKind.AbstractKeyword))
                ? [.. own.Where(HasBody)] : [.. same.Where(m => HasBody(m) && Fits(m, count) && (own.Count > 0 || m.Modifiers.Any(SyntaxKind.StaticKeyword)))];
        }

        var candidates = same.Where(m => HasBody(m) && (Fits(m, count) || (IsExtension(m) && Fits(m, count + 1)))).ToList();
        if (target is IdentifierNameSyntax or MemberAccessExpressionSyntax or QualifiedNameSyntax && candidates.Where(m => IsOf(m, target)).ToList() is { Count: > 0 } direct)
        {
            return [.. direct];
        }

        candidates.RemoveAll(m => !Takes(m));
        if (candidates.Exists(m => IsExtension(m) && _index.Sees(call, SourceIndex.NamespaceOf(m))))
        {
            candidates.RemoveAll(m => IsExtension(m) && !_index.Sees(call, SourceIndex.NamespaceOf(m)));
        }

        return [.. candidates];
    }

    private static bool HasBody(MethodDeclarationSyntax method) => method.Body is not null || method.ExpressionBody is not null;

    private static bool IsExtension(MethodDeclarationSyntax method) =>
        (method.ParameterList.Parameters is [var first, ..] && first.Modifiers.Any(SyntaxKind.ThisKeyword)) || Receiver(method) is not null;

    /// <summary>What an "extension(IServiceCollection services) { }" block around a method is for: a block has no name.</summary>
    private static ParameterListSyntax? Receiver(MethodDeclarationSyntax method) =>
        method.Parent is TypeDeclarationSyntax type && string.IsNullOrEmpty(type.Identifier.ValueText) ? type.ParameterList : null;

    /// <summary>It is handed something services are registered on, or has some of its own.</summary>
    private static bool Takes(MethodDeclarationSyntax method) =>
        method.ParameterList.Parameters.Any(p => s_setupTypes.Contains(SourceIndex.SimpleName(p.Type)))
        || Receiver(method)?.Parameters.Any(p => s_setupTypes.Contains(SourceIndex.SimpleName(p.Type))) == true
        || WantedPattern.IsMatch(method.ToString());

    private static bool Fits(MethodDeclarationSyntax method, int count)
    {
        var parameters = method.ParameterList.Parameters;
        var isOpen = parameters is [.., var last] && last.Modifiers.Any(SyntaxKind.ParamsKeyword);
        return count >= parameters.Count(p => p.Default is null) - (isOpen ? 1 : 0) && (isOpen || count <= parameters.Count);
    }

    // ------------------------------------------------------------ what it registers

    /// <param name="isReached">False to only look for registrations in code nothing calls.</param>
    private void Read(SyntaxNode node, SyntaxNode body, List<Registration> into, bool isReached)
    {
        IReadOnlyList<IReadOnlyList<Turn>> Here() => isReached ? Ways(node, body) : [Turns.Of(node, body)];
        switch (node)
        {
            case ObjectCreationExpressionSyntax { Type: var type, ArgumentList.Arguments: var arguments } created when SourceIndex.SimpleName(type) == "ServiceDescriptor":
                if (arguments is [{ Expression: TypeOfExpressionSyntax service }, var second, ..])
                {
                    into.Add(Made(_types.Resolve(service.Type), LifetimeOf(arguments, 2) ?? (arguments.Count == 2 ? ServiceLifetimeKind.Singleton : null), second.Expression, created, Here(), null));
                }
                else if (isReached)
                {
                    Doubts.Add($"new ServiceDescriptor({AuthReader.Flat(arguments.ToString())}) registers types picked while the app starts");
                }

                break;
            case InvocationExpressionSyntax call:
                ReadCall(call, Here(), into, isReached);
                break;
        }
    }

    private void ReadCall(InvocationExpressionSyntax call, IReadOnlyList<IReadOnlyList<Turn>> ways, List<Registration> into, bool isReached)
    {
        var name = SourceIndex.SimpleName(call.Expression is MemberBindingExpressionSyntax binding ? binding.Name : call.Expression);
        var target = (call.Expression as MemberAccessExpressionSyntax)?.Expression;
        var arguments = call.ArgumentList.Arguments;
        var types = ((call.Expression as MemberAccessExpressionSyntax)?.Name as GenericNameSyntax ?? (call.Expression as MemberBindingExpressionSyntax)?.Name as GenericNameSyntax)?.TypeArgumentList.Arguments.ToList() ?? [];
        var own = Targets(call);
        if (own.Count > 0)
        {
            // AddStore<SqlBookStore>() of the solution, with AddScoped<IStore, T>() inside.
            if (isReached && types.Count > 0 && own.Exists(m => m.DescendantNodes().OfType<GenericNameSyntax>().Any(g => g.TypeArgumentList.Arguments.OfType<IdentifierNameSyntax>().Any(a => _types.Resolve(a).HasParameter))))
            {
                Mention(name, types.Select(t => _types.Resolve(t)));
            }

            return;
        }

        if (isReached)
        {
            Calls.Add(new SetupCall(name, call, ways));
        }

        var core = CorePattern.Match(name);
        var isDescriptor = target is not null && SourceIndex.SimpleName(target) == "ServiceDescriptor" && name.Replace("Keyed", string.Empty, StringComparison.Ordinal) is "Singleton" or "Scoped" or "Transient" or "Describe";
        if (core.Success || isDescriptor)
        {
            var keyed = name.Contains("Keyed", StringComparison.Ordinal);
            var lifetime = name == "Describe" ? LifetimeOf(arguments, 2) : Parse(core.Success ? core.Groups["lifetime"].Value : name.Replace("Keyed", string.Empty, StringComparison.Ordinal));
            ReadCore(call, name, types, arguments, keyed, lifetime, ways, into, isReached);
            return;
        }

        if (ContextPattern.IsMatch(name) || (name is "AddSqlServer" or "AddSqlite" or "AddNpgsql" or "AddCosmos" && types.Count == 1))
        {
            ReadContext(call, name, types, arguments, ways, into);
            return;
        }

        switch (name)
        {
            case "AddHostedService":
                if (types.Count == 1)
                {
                    var worker = _types.Resolve(types[0]);
                    into.Add(new Registration(ServiceRef.Plain("IHostedService"), ServiceLifetimeKind.Singleton, arguments.Count == 0 ? worker : null, call, ways) { Factory = arguments.FirstOrDefault()?.Expression, RunsAlone = true });
                }
                else if (arguments.Count == 1)
                {
                    into.Add(new Registration(ServiceRef.Plain("IHostedService"), ServiceLifetimeKind.Singleton, null, call, ways) { Factory = arguments[0].Expression, RunsAlone = true });
                }

                return;
            case "AddExceptionHandler" when types.Count == 1:
                into.Add(new Registration(ServiceRef.Plain("IExceptionHandler"), ServiceLifetimeKind.Singleton, _types.Resolve(types[0]), call, ways) { RunsAlone = true });
                return;
            case "AddScheme" when types.Count == 2:
                into.Add(new Registration(_types.Resolve(types[1]), ServiceLifetimeKind.Transient, _types.Resolve(types[1]), call, ways) { RunsAlone = true });
                return;
            case "AddHttpClient" or "AddTypedClient" or "AddRefitClient" or "AddGrpcClient" when types.Count > 0:
                var isMade = name is "AddHttpClient" or "AddTypedClient";
                var factory = arguments.Select(a => a.Expression).OfType<LambdaExpressionSyntax>().FirstOrDefault(l => l is ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters.Count: 2 } && isMade && types.Count == 1 && l.ExpressionBody is ObjectCreationExpressionSyntax);
                into.Add(new Registration(_types.Resolve(types[0]), ServiceLifetimeKind.Transient, isMade && factory is null ? _types.Resolve(types[^1]) : null, call, ways) { Given = "HttpClient" });
                return;
            case "AddIdentity" or "AddIdentityCore" or "AddDefaultIdentity" or "AddIdentityApiEndpoints" or "AddEntityFrameworkStores" or "AddRoles":
                return;
        }

        if (!isReached || !IsSetup(target, call))
        {
            return;
        }

        if (InjectionCatalog.OtherContainerPattern.IsMatch(name))
        {
            Doubts.Add($"{name}() brings another container, which registers services in its own ways");
        }
        else if (name == "Scan" || (AssemblyPattern.IsMatch(call.ArgumentList.ToString()) && !InjectionCatalog.IsOwnScanner(name) && name.StartsWith("Add", StringComparison.Ordinal)))
        {
            Doubts.Add($"{name}() looks for the services in an assembly while the app starts");
        }
        else if (name is "Add" or "TryAdd" or "TryAddEnumerable" or "Insert" or "Replace" && !arguments.ToString().Contains("ServiceDescriptor", StringComparison.Ordinal) && target is not null && LastWord(target) is var on && on.EndsWith("services", StringComparison.OrdinalIgnoreCase))
        {
            Doubts.Add($"{AuthReader.Flat(call.ToString())} registers something this app can't read");
        }
        else if (name is "RemoveAll" or "Remove" && (types.Count == 1 || arguments is [{ Expression: TypeOfExpressionSyntax }]))
        {
            Mention(name, [_types.Resolve(types.Count == 1 ? types[0] : ((TypeOfExpressionSyntax)arguments[0].Expression).Type)]);
        }
        else if (!InjectionCatalog.IsPlain(name) && name.Length > 3 && (name.StartsWith("Add", StringComparison.Ordinal) || name.StartsWith("Use", StringComparison.Ordinal) || name.StartsWith("Register", StringComparison.Ordinal)))
        {
            Packages.Add(name + "()");
            Mention(name, types.Concat(call.ArgumentList.DescendantNodes().OfType<TypeOfExpressionSyntax>().Select(t => t.Type)).Select(t => _types.Resolve(t))
                .Concat(call.ArgumentList.DescendantNodes().OfType<GenericNameSyntax>().SelectMany(g => g.TypeArgumentList.Arguments).Select(t => _types.Resolve(t))));
        }
    }

    /// <summary>Services named in a call that may register them.</summary>
    public Dictionary<string, string> Mentions { get; } = new(StringComparer.Ordinal);

    private void Mention(string call, IEnumerable<ServiceRef> services)
    {
        foreach (var service in services)
        {
            Mentions.TryAdd(service.OpenId, call);
        }
    }

    private static string LastWord(ExpressionSyntax target) => target is MemberAccessExpressionSyntax member ? member.Name.Identifier.ValueText : target.ToString();

    /// <summary>It is called on a list of services or a builder: "db.Books.Add(...)" isn't.</summary>
    private static bool IsSetup(ExpressionSyntax? target, SyntaxNode call)
    {
        while (target is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax before })
        {
            target = before.Expression;
        }

        if (target is null)
        {
            return false;
        }

        if (target.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Any(n => ReceiverPattern.IsMatch(n.Identifier.ValueText)))
        {
            return true;
        }

        var root = target.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().FirstOrDefault()?.Identifier.ValueText;
        return call.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()?.ParameterList.Parameters.Any(p => p.Identifier.ValueText == root && s_setupTypes.Contains(SourceIndex.SimpleName(p.Type))) == true
            // cfg => cfg.AddConsumer<T>(): the options of a call on them.
            || call.Ancestors().OfType<LambdaExpressionSyntax>().Any(l => l.DescendantNodes().OfType<ParameterSyntax>().Any(p => p.Identifier.ValueText == root)
                && l.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: var outer } } } && IsSetup(outer, l.Parent.Parent.Parent));
    }

    private static ServiceLifetimeKind? Parse(string lifetime) => lifetime switch
    {
        "Singleton" => ServiceLifetimeKind.Singleton, "Scoped" => ServiceLifetimeKind.Scoped, "Transient" => ServiceLifetimeKind.Transient, _ => null,
    };

    private static ServiceLifetimeKind? LifetimeOf(SeparatedSyntaxList<ArgumentSyntax> arguments, int from) =>
        arguments.Skip(from).Select(a => a.Expression).OfType<MemberAccessExpressionSyntax>().Where(m => SourceIndex.SimpleName(m.Expression) == "ServiceLifetime").Select(m => Parse(m.Name.Identifier.ValueText)).FirstOrDefault();

    private void ReadCore(InvocationExpressionSyntax call, string name, List<TypeSyntax> types, SeparatedSyntaxList<ArgumentSyntax> all, bool keyed, ServiceLifetimeKind? lifetime,
        IReadOnlyList<IReadOnlyList<Turn>> ways, List<Registration> into, bool isReached)
    {
        // Called as a static method: ServiceCollectionServiceExtensions.AddScoped<A>(services).
        var arguments = all.Select(a => a.Expression).ToList();
        if (name != "Describe" && call.Expression is MemberAccessExpressionSyntax { Expression: var on } && SourceIndex.SimpleName(on).EndsWith("Extensions", StringComparison.Ordinal) && arguments.Count > 0)
        {
            arguments.RemoveAt(0);
        }

        ServiceRef? service = null;
        if (types.Count > 0)
        {
            service = _types.Resolve(types[0]);
        }
        else if (arguments is [TypeOfExpressionSyntax of, ..])
        {
            service = _types.Resolve(of.Type);
            arguments.RemoveAt(0);
        }

        ServiceKeyRef? key = null;
        if (keyed && arguments.Count > 0)
        {
            key = Key(arguments[0]);
            arguments.RemoveAt(0);
        }

        var given = arguments.FirstOrDefault();
        if (service is null)
        {
            var type = given switch
            {
                LambdaExpressionSyntax { ExpressionBody: { } made } => TypeOf(made),
                LambdaExpressionSyntax { Block: { } block } => block.DescendantNodes().OfType<ReturnStatementSyntax>().Select(r => r.Expression is null ? null : TypeOf(r.Expression)).FirstOrDefault(),
                null => null,
                _ => TypeOf(given),
            };
            if (type is null || arguments.Count > 1)
            {
                if (isReached)
                {
                    Doubts.Add($"{name}({AuthReader.Flat(all.ToString())}) registers a type that can't be read from the code");
                }

                return;
            }

            service = _types.Resolve(type);
        }

        if (service.HasParameter)
        {
            if (isReached && call.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault() is { } method)
            {
                // IRepository<T> in AddEntity<T>(): with which types depends on who calls it.
                Mention(method.Identifier.ValueText, [service]);
            }

            return;
        }

        if (types.Count > 1)
        {
            into.Add(new Registration(service, lifetime, given is null ? _types.Resolve(types[1]) : null, call, ways) { Key = key, Factory = given });
            return;
        }

        into.Add(Made(service, lifetime, given, call, ways, key));
    }

    private Registration Made(ServiceRef service, ServiceLifetimeKind? lifetime, ExpressionSyntax? by, SyntaxNode call, IReadOnlyList<IReadOnlyList<Turn>> ways, ServiceKeyRef? key) =>
        new(service, lifetime, by switch { null => service, TypeOfExpressionSyntax of => _types.Resolve(of.Type), _ => null }, call, ways) { Key = key, Factory = by is TypeOfExpressionSyntax ? null : by };

    public ServiceKeyRef Key(ExpressionSyntax key) =>
        key is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "AnyKey" } ? new ServiceKeyRef("any", IsAny: true)
        : _index.Text(key) is { } text ? new ServiceKeyRef(text)
        // An enum value: the same words are the same key.
        : key is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax or MemberAccessExpressionSyntax } member && char.IsUpper(member.ToString()[0])
            ? new ServiceKeyRef($"{SourceIndex.SimpleName(member.Expression)}.{member.Name}")
        : new ServiceKeyRef(AuthReader.Flat(key.ToString()), IsUnread: true);

    /// <summary>The type an expression has, when it is plain to see.</summary>
    private static TypeSyntax? TypeOf(ExpressionSyntax expression)
    {
        switch (expression)
        {
            case ObjectCreationExpressionSyntax made:
                return made.Type;
            case CastExpressionSyntax cast:
                return cast.Type;
            case ParenthesizedExpressionSyntax inner:
                return TypeOf(inner.Expression);
            case PostfixUnaryExpressionSyntax bang:
                return TypeOf(bang.Operand);
            case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression } either:
                return TypeOf(either.Left);
            case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name: GenericNameSyntax { Identifier.ValueText: "Get" or "GetRequiredService" or "GetService" or "GetRequiredKeyedService" or "CreateInstance", TypeArgumentList.Arguments: [var one] } } }:
                return one;
            case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Value", Expression: InvocationExpressionSyntax asked } when TypeOf(asked) is GenericNameSyntax { TypeArgumentList.Arguments: [var option] }:
                return option;
            case MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "TimeProvider" } type, Name.Identifier.ValueText: "System" }:
                return type;
            case IdentifierNameSyntax name:
                foreach (var scope in name.Ancestors())
                {
                    var statements = scope switch
                    {
                        BlockSyntax block => block.Statements,
                        CompilationUnitSyntax unit => unit.Members.OfType<GlobalStatementSyntax>().Select(g => g.Statement),
                        _ => Enumerable.Empty<StatementSyntax>(),
                    };
                    foreach (var local in statements.OfType<LocalDeclarationStatementSyntax>())
                    {
                        if (local.Declaration.Variables.FirstOrDefault(v => v.Identifier.ValueText == name.Identifier.ValueText) is { } variable)
                        {
                            return !local.Declaration.Type.IsVar ? local.Declaration.Type : variable.Initializer?.Value is { } value && value != expression ? TypeOf(value) : null;
                        }
                    }

                    var parameters = scope switch
                    {
                        MethodDeclarationSyntax method => method.ParameterList.Parameters,
                        LocalFunctionStatementSyntax function => function.ParameterList.Parameters,
                        ParenthesizedLambdaExpressionSyntax lambda => lambda.ParameterList.Parameters,
                        _ => default,
                    };
                    if (parameters.FirstOrDefault(p => p.Identifier.ValueText == name.Identifier.ValueText) is { } parameter)
                    {
                        return parameter.Type;
                    }

                    if (scope is TypeDeclarationSyntax type)
                    {
                        return type.Members.OfType<FieldDeclarationSyntax>().FirstOrDefault(f => f.Declaration.Variables.Any(v => v.Identifier.ValueText == name.Identifier.ValueText))?.Declaration.Type
                               ?? type.Members.OfType<PropertyDeclarationSyntax>().FirstOrDefault(p => p.Identifier.ValueText == name.Identifier.ValueText)?.Type;
                    }
                }

                return null;
            default:
                return null;
        }
    }

    /// <summary>A context comes with its options, and a factory with both.</summary>
    private void ReadContext(InvocationExpressionSyntax call, string name, List<TypeSyntax> types, SeparatedSyntaxList<ArgumentSyntax> arguments, IReadOnlyList<IReadOnlyList<Turn>> ways, List<Registration> into)
    {
        if (types.Count == 0)
        {
            return;
        }

        var service = _types.Resolve(types[0]);
        var context = _types.Resolve(types[^1]);
        var isFactory = name.EndsWith("Factory", StringComparison.Ordinal);
        var isPool = name.Contains("Pool", StringComparison.Ordinal);
        // The lifetime of the context comes first and the one of its options after, unless they are named.
        var given = arguments.Where(a => a.Expression is MemberAccessExpressionSyntax m && SourceIndex.SimpleName(m.Expression) == "ServiceLifetime")
            .Select(a => (Name: a.NameColon?.Name.Identifier.ValueText, Lifetime: Parse(((MemberAccessExpressionSyntax)a.Expression).Name.Identifier.ValueText))).ToList();
        var ofOptions = given.Find(g => g.Name == "optionsLifetime").Lifetime ?? (given.Count > 1 && given[1].Name is null ? given[1].Lifetime : null);
        var ofContext = given.Find(g => g.Name is null or "contextLifetime" or "lifetime").Lifetime;
        var options = ofOptions ?? (isFactory || isPool ? ofContext ?? ServiceLifetimeKind.Singleton : ofContext == ServiceLifetimeKind.Singleton ? ServiceLifetimeKind.Singleton : ServiceLifetimeKind.Scoped);
        into.Add(new Registration(service, isFactory ? ServiceLifetimeKind.Scoped : ofContext ?? ServiceLifetimeKind.Scoped, context, call, ways));
        if (service.Id != context.Id)
        {
            into.Add(new Registration(context, ofContext ?? ServiceLifetimeKind.Scoped, context, call, ways) { IsImplied = true });
        }

        into.Add(new Registration(ServiceRef.Generic("DbContextOptions", context), options, null, call, ways) { IsImplied = true });
        into.Add(new Registration(ServiceRef.Plain("DbContextOptions"), options, null, call, ways) { IsImplied = true });
        if (isFactory)
        {
            into.Add(new Registration(ServiceRef.Generic("IDbContextFactory", context), ofContext ?? ServiceLifetimeKind.Singleton, null, call, ways));
        }
    }

    // ------------------------------------------------------------ registrations nothing gets to

    private List<(MethodDeclarationSyntax Method, Registration Registration)>? _unreached;

    /// <summary>A method that registers a service but isn't called from the start; <c>IsUsed</c> when its name shows up elsewhere.</summary>
    public (MethodDeclarationSyntax Method, bool IsUsed)? Unreached(ServiceRef service)
    {
        if (_unreached is null)
        {
            _unreached = [];
            foreach (var method in _methods.Values.SelectMany(m => m).Where(m => HasBody(m) && !_reached.ContainsKey(m)))
            {
                var found = new List<Registration>();
                foreach (var node in Nodes(method))
                {
                    Read(node, method, found, false);
                }

                _unreached.AddRange(found.Select(r => (method, r)));
            }
        }

        var by = _unreached.Find(u => u.Registration.Service.Answers(service)).Method;
        if (by is null)
        {
            return null;
        }

        var name = by.Identifier.ValueText;
        var isUsed = by.Modifiers.Any(SyntaxKind.OverrideKeyword)
            || (by.Parent is TypeDeclarationSyntax { BaseList: not null } && !by.Modifiers.Any(SyntaxKind.StaticKeyword))
            || by.Parent is not TypeDeclarationSyntax
            || _files.Sum(f => Regex.Count(f.Text, $@"\b{Regex.Escape(name)}\b")) > _methods[name].Count;
        return (by, isUsed);
    }
}
