using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DevToolsHub.Repos.Core;

/// <summary>A service something asks for.</summary>
/// <param name="IsOptional">The parameter has a default value: the app works without it.</param>
/// <param name="IsKept">It comes from the container of who asks, so it lives as long: not from a scope made for it.</param>
internal sealed record Need(ServiceRef Service, ServiceKeyRef? Key, bool IsOptional, bool IsKept, InjectionPlace Place);

/// <summary>Something the app makes with dependency injection.</summary>
/// <param name="Lifetime">Null when it doesn't matter (it lives in a request) or isn't known.</param>
/// <param name="Constructors">What each constructor asks for; the container takes one it can fill.</param>
/// <param name="Needs">What it asks for besides: GetRequiredService, [FromServices], [Inject].</param>
internal sealed record Consumer(string Name, ServiceLifetimeKind? Lifetime, IReadOnlyList<IReadOnlyList<Need>> Constructors, IReadOnlyList<Need> Needs, IReadOnlyList<IReadOnlyList<Turn>> Ways, InjectionPlace Place)
{
    /// <summary>Why it may never be made by this app, or null.</summary>
    public string? Doubt { get; init; }

    /// <summary>Middleware written by convention: made once, when the app starts.</summary>
    public bool IsMiddleware { get; init; }

    /// <summary>It is the start of the app: what it asks for comes from the root container.</summary>
    public bool IsRoot { get; init; }
}

/// <summary>Finds what an app makes with dependency injection, and what each asks for.</summary>
internal sealed partial class InjectionConsumers(EndpointProject host, IReadOnlyList<EndpointProject> projects, IReadOnlySet<EndpointProject> shared, SourceIndex index, ServiceTypes types, InjectionSetup setup, CancellationToken cancellationToken)
{
    private static readonly HashSet<string> s_maps = new(StringComparer.Ordinal) { "Map", "MapGet", "MapPost", "MapPut", "MapDelete", "MapPatch", "MapMethods", "MapFallback" };

    private readonly Dictionary<SyntaxNode, (IReadOnlyList<IReadOnlyList<Need>> Constructors, IReadOnlyList<Need> Needs)> _classes = [];

    public List<Consumer> All { get; } = [];

    public void Run()
    {
        foreach (var registration in setup.Registrations.ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            AddRegistration(registration);
        }

        foreach (var call in setup.Calls)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AddCall(call);
        }

        AddStart();
        if (setup.Has("AddControllers") || setup.Has("AddControllersWithViews") || setup.Has("AddMvc") || setup.Has("AddMvcCore"))
        {
            AddControllers();
        }

        if (setup.Has("AddRazorPages") || setup.Has("AddMvc"))
        {
            AddDerived("PageModel");
        }

        AddHandlers();
        AddRazor();
    }

    /// <summary>What an implementation asks for, for who follows what a service brings with it.</summary>
    public (IReadOnlyList<IReadOnlyList<Need>> Constructors, IReadOnlyList<Need> Needs) Of(Registration registration)
    {
        if (registration.Implementation?.Type is { } type)
        {
            return Class(type, registration.Given);
        }

        return ([], registration.Factory is LambdaExpressionSyntax lambda ? Factory(lambda) : []);
    }

    private void AddRegistration(Registration registration)
    {
        if (registration.IsImplied)
        {
            return;
        }

        var (constructors, needs) = Of(registration);
        if (constructors.Count > 0 || needs.Count > 0)
        {
            var name = registration.Implementation?.Name ?? registration.Service.Name;
            All.Add(new Consumer(name, registration.Lifetime, constructors, needs, registration.Ways, Place(name, registration.Call)));
        }
    }

    // ------------------------------------------------------------ classes

    private (IReadOnlyList<IReadOnlyList<Need>> Constructors, IReadOnlyList<Need> Needs) Class(SourceType type, string? given = null)
    {
        var key = type.Declarations[0];
        if (!_classes.TryGetValue(key, out var found))
        {
            _classes[key] = found = (Constructors(type), Asked(type));
        }

        return given is null ? found : ([.. found.Constructors.Select(c => (IReadOnlyList<Need>)[.. c.Where(n => n.Service.Known != given)])], found.Needs);
    }

    private List<IReadOnlyList<Need>> Constructors(SourceType type)
    {
        var made = type.Declarations.SelectMany(d => d.Members).OfType<ConstructorDeclarationSyntax>().Where(c => c.Modifiers.Any(SyntaxKind.PublicKeyword)).ToList();
        var chosen = made.Where(c => c.AttributeLists.SelectMany(l => l.Attributes).Any(a => AuthReader.Name(a) == "ActivatorUtilitiesConstructor")).ToList();
        var lists = (chosen.Count > 0 ? chosen : made).Select(c => c.ParameterList).ToList();
        if (chosen.Count == 0 && type.Declarations.Select(d => d.ParameterList).FirstOrDefault(p => p is not null) is { } primary)
        {
            lists.Add(primary);
        }

        return [.. lists.Select(l => (IReadOnlyList<Need>)[.. l.Parameters.Select(p => Parameter(p, $"{type.Name}({p.Type} {p.Identifier.ValueText})", true)).OfType<Need>()])];
    }

    private Need? Parameter(ParameterSyntax parameter, string text, bool isKept)
    {
        if (parameter.Type is null || parameter.Modifiers.Any(m => m.IsKind(SyntaxKind.OutKeyword) || m.IsKind(SyntaxKind.RefKeyword)))
        {
            return null;
        }

        var attributes = parameter.AttributeLists.SelectMany(l => l.Attributes).ToList();
        if (attributes.Exists(a => AuthReader.Name(a) == "ServiceKey"))
        {
            return null;
        }

        var service = types.Resolve(parameter.Type);
        ServiceKeyRef? key = null;
        if (attributes.Find(a => AuthReader.Name(a) == "FromKeyedServices") is { } keyed)
        {
            // Without a value it takes the key of the service around it.
            key = keyed.ArgumentList?.Arguments.FirstOrDefault()?.Expression is { } value ? setup.Key(value) : new ServiceKeyRef("the key it is asked with", IsUnread: true);
        }

        return service.HasParameter && service.Arguments.Count == 0 ? null : new Need(service, key, parameter.Default is not null, isKept, Place(text, parameter));
    }

    /// <summary>GetRequiredService in the code of a class.</summary>
    private List<Need> Asked(SourceType type)
    {
        var needs = new List<Need>();
        foreach (var part in type.Declarations)
        {
            // Text first: most classes have none.
            var text = part.ToString();
            if (!text.Contains("GetRequired", StringComparison.Ordinal))
            {
                continue;
            }

            var providers = part.Members.OfType<FieldDeclarationSyntax>().Where(f => SourceIndex.SimpleName(f.Declaration.Type) == "IServiceProvider").SelectMany(f => f.Declaration.Variables).Select(v => v.Identifier.ValueText)
                .Concat(part.Members.OfType<PropertyDeclarationSyntax>().Where(p => SourceIndex.SimpleName(p.Type) == "IServiceProvider").Select(p => p.Identifier.ValueText))
                .Concat(part.ParameterList?.Parameters.Where(p => SourceIndex.SimpleName(p.Type) == "IServiceProvider").Select(p => p.Identifier.ValueText) ?? []).ToHashSet(StringComparer.Ordinal);
            foreach (var call in part.DescendantNodes(n => n == part || n is not TypeDeclarationSyntax).OfType<InvocationExpressionSyntax>())
            {
                if (Required(call) is { } need)
                {
                    var on = ((MemberAccessExpressionSyntax)call.Expression).Expression;
                    var name = on is MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } own ? own.Name.Identifier.ValueText : on.ToString();
                    var isParameter = call.Ancestors().OfType<ConstructorDeclarationSyntax>().FirstOrDefault()?.ParameterList.Parameters.Any(p => p.Identifier.ValueText == name && SourceIndex.SimpleName(p.Type) == "IServiceProvider") == true;
                    needs.Add(need with { IsKept = isParameter || (providers.Contains(name) && !IsShadowed(call, name)) });
                }
            }
        }

        return needs;
    }

    private static bool IsShadowed(SyntaxNode at, string name) => at.Ancestors().TakeWhile(a => a is not TypeDeclarationSyntax).Any(a => a switch
    {
        MethodDeclarationSyntax method => method.ParameterList.Parameters.Any(p => p.Identifier.ValueText == name),
        LambdaExpressionSyntax lambda => Parameters(lambda).Any(p => p.Identifier.ValueText == name),
        BlockSyntax block => block.Statements.OfType<LocalDeclarationStatementSyntax>().SelectMany(l => l.Declaration.Variables).Any(v => v.Identifier.ValueText == name),
        _ => false,
    });

    private static SeparatedSyntaxList<ParameterSyntax> Parameters(LambdaExpressionSyntax lambda) => lambda switch
    {
        SimpleLambdaExpressionSyntax simple => SyntaxFactory.SingletonSeparatedList(simple.Parameter),
        ParenthesizedLambdaExpressionSyntax full => full.ParameterList.Parameters,
        _ => default,
    };

    /// <summary>provider.GetRequiredService&lt;T&gt;(), or with typeof(T), or keyed. GetService gives null, and that may be fine.</summary>
    private Need? Required(InvocationExpressionSyntax call)
    {
        if (call.Expression is not MemberAccessExpressionSyntax { Name: var name } || name.Identifier.ValueText is not ("GetRequiredService" or "GetRequiredKeyedService"))
        {
            return null;
        }

        var arguments = call.ArgumentList.Arguments;
        var type = (name as GenericNameSyntax)?.TypeArgumentList.Arguments[0] ?? (arguments.FirstOrDefault()?.Expression as TypeOfExpressionSyntax)?.Type;
        if (type is null)
        {
            return null;
        }

        var service = types.Resolve(type);
        if (service.HasParameter && service.Arguments.Count == 0)
        {
            return null;
        }

        var key = name.Identifier.ValueText == "GetRequiredKeyedService" ? arguments.LastOrDefault() is { } last && last.Expression is not TypeOfExpressionSyntax ? setup.Key(last.Expression) : new ServiceKeyRef("?", IsUnread: true) : null;
        return new Need(service, key, false, false, Place($"{name.Identifier.ValueText}<{service.Name}>()", call));
    }

    /// <summary>What sp => new Books(sp.GetRequiredService&lt;Store&gt;()) asks for.</summary>
    private List<Need> Factory(LambdaExpressionSyntax lambda)
    {
        var provider = Parameters(lambda).FirstOrDefault()?.Identifier.ValueText;
        var needs = new List<Need>();
        foreach (var call in lambda.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var on = (call.Expression as MemberAccessExpressionSyntax)?.Expression.ToString();
            if (Required(call) is { } need)
            {
                needs.Add(need with { IsKept = on == provider });
            }
            else if (on == "ActivatorUtilities" && call is { Expression: MemberAccessExpressionSyntax { Name: GenericNameSyntax { Identifier.ValueText: "CreateInstance", TypeArgumentList.Arguments: [var made] } }, ArgumentList.Arguments: [{ Expression: IdentifierNameSyntax from }] }
                && from.Identifier.ValueText == provider && types.Resolve(made).Type is { } type && Class(type) is { Constructors: [var only] })
            {
                needs.AddRange(only);
            }
        }

        return needs;
    }

    // ------------------------------------------------------------ calls that make something

    private void AddClass(TypeSyntax? name, IReadOnlyList<IReadOnlyList<Turn>> ways, SyntaxNode at, ServiceLifetimeKind? lifetime = null)
    {
        if (name is not null && types.Resolve(name).Type is { } type)
        {
            AddClass(type, ways, at, lifetime);
        }
    }

    private void AddClass(SourceType type, IReadOnlyList<IReadOnlyList<Turn>> ways, SyntaxNode at, ServiceLifetimeKind? lifetime = null, string? doubt = null)
    {
        var (constructors, needs) = Class(type);
        All.Add(new Consumer(type.Name, lifetime, constructors, [.. needs, .. Inherited(type)], ways, Place(type.Name, at)) { Doubt = doubt });
    }

    private IEnumerable<Need> Inherited(SourceType type) => index.Bases(type, out _, out _).Skip(1).Where(b => b.Declarations[0] is not InterfaceDeclarationSyntax).SelectMany(b => Class(b).Needs);

    private void AddCall(SetupCall call)
    {
        var generic = ((call.Call.Expression as MemberAccessExpressionSyntax)?.Name as GenericNameSyntax)?.TypeArgumentList.Arguments;
        var arguments = call.Call.ArgumentList.Arguments;
        var typeOf = (arguments.FirstOrDefault()?.Expression as TypeOfExpressionSyntax)?.Type;
        var on = (call.Call.Expression as MemberAccessExpressionSyntax)?.Expression;
        switch (call.Name)
        {
            case "UseMiddleware":
                AddMiddleware(generic is [var middleware] ? middleware : typeOf, arguments.Count - (typeOf is null ? 0 : 1), call);
                break;
            case "MapHub" or "MapGrpcService" when generic is [var service]:
                AddClass(service, call.Ways, call.Call);
                break;
            case "AddEndpointFilter" when generic is { Count: > 0 } filters:
                AddClass(filters[^1], call.Ways, call.Call);
                break;
            case "AddCheck" when generic is [var check]:
                AddClass(check, call.Ways, call.Call);
                break;
            case "Add" when on is not null && SourceIndex.SimpleName(on) == "Filters":
                AddClass(generic is [var filter] ? filter : typeOf, call.Ways, call.Call);
                break;
            case "AddService" when on is not null && SourceIndex.SimpleName(on) == "Filters":
                AddDirect(generic is [var asked] ? asked : typeOf, call);
                break;
            case "AddHttpMessageHandler" when generic is [var handler]:
                AddDirect(handler, call);
                break;
            default:
                if (s_maps.Contains(call.Name) && arguments.Count > 1)
                {
                    AddEndpoint(arguments[^1].Expression, call);
                }

                break;
        }
    }

    /// <summary>A call that takes a service from the container by its own type.</summary>
    private void AddDirect(TypeSyntax? type, SetupCall call)
    {
        if (type is not null && types.Resolve(type) is { HasParameter: false } service)
        {
            All.Add(new Consumer($"{call.Name}<{service.Name}>()", null, [], [new Need(service, null, false, false, Place($"{call.Name}<{service.Name}>()", call.Call))], call.Ways, Place(call.Name, call.Call)));
        }
    }

    private void AddMiddleware(TypeSyntax? name, int given, SetupCall call)
    {
        if (name is null || types.Resolve(name) is not { Type: { } type } service)
        {
            return;
        }

        if (index.Bases(type, out _, out var outside).SelectMany(b => b.BaseNames).Concat(outside).Contains("IMiddleware"))
        {
            // It is taken from the container on every request.
            AddDirect(name, call);
            return;
        }

        var (constructors, needs) = Class(type);
        var invoked = type.Methods.Where(m => m.Identifier.ValueText is "Invoke" or "InvokeAsync" && m.Modifiers.Any(SyntaxKind.PublicKeyword)).SelectMany(m => m.ParameterList.Parameters.Skip(1))
            .Select(p => Parameter(p, $"{type.Name}.InvokeAsync({p.Type} {p.Identifier.ValueText})", false)).OfType<Need>();
        // What UseMiddleware is given fills some of the constructor, and which isn't known.
        var asked = constructors.Select(c => (IReadOnlyList<Need>)[.. c.Where(n => n.Service.Known != "RequestDelegate").Select(n => given > 0 ? n with { IsOptional = true } : n)]).ToList();
        All.Add(new Consumer(service.Name, ServiceLifetimeKind.Singleton, asked, [.. needs, .. invoked], call.Ways, Place(type.Name, call.Call)) { IsMiddleware = true });
    }

    private void AddEndpoint(ExpressionSyntax handler, SetupCall call)
    {
        var parameters = handler switch
        {
            LambdaExpressionSyntax lambda => [.. Parameters(lambda)],
            IdentifierNameSyntax or MemberAccessExpressionSyntax => Handler(handler),
            _ => new List<ParameterSyntax>(),
        };
        var name = $"{call.Name}({call.Call.ArgumentList.Arguments[0]})";
        var needs = new List<Need>();
        foreach (var parameter in parameters)
        {
            if (Parameter(parameter, $"{name}: {parameter.Type} {parameter.Identifier.ValueText}", false) is not { } need)
            {
                continue;
            }

            // A class nobody registered is read from the body of the request; an interface can't be.
            var attributes = parameter.AttributeLists.SelectMany(l => l.Attributes).Select(AuthReader.Name).ToList();
            if (attributes.Contains("FromServices") || need.Key is not null
                || (attributes.Count == 0 && need.Service.Type?.Declarations[0] is InterfaceDeclarationSyntax && !need.Service.Type.Declarations.Any(d => d.Members.OfType<MethodDeclarationSyntax>().Any(m => m.Identifier.ValueText is "BindAsync" or "TryParse"))))
            {
                needs.Add(need);
            }
        }

        if (needs.Count > 0)
        {
            All.Add(new Consumer(name, null, [], needs, call.Ways, Place(name, call.Call)));
        }
    }

    private List<ParameterSyntax> Handler(ExpressionSyntax handler)
    {
        var name = SourceIndex.SimpleName(handler);
        if (handler is IdentifierNameSyntax)
        {
            foreach (var scope in handler.Ancestors())
            {
                var local = scope switch
                {
                    BlockSyntax block => block.Statements.OfType<LocalFunctionStatementSyntax>(),
                    CompilationUnitSyntax unit => unit.Members.OfType<GlobalStatementSyntax>().Select(g => g.Statement).OfType<LocalFunctionStatementSyntax>(),
                    _ => [],
                };
                if (local.FirstOrDefault(f => f.Identifier.ValueText == name) is { } function)
                {
                    return [.. function.ParameterList.Parameters];
                }

                if (scope is TypeDeclarationSyntax type)
                {
                    var own = type.Members.OfType<MethodDeclarationSyntax>().Where(m => m.Identifier.ValueText == name).ToList();
                    return own is [var one] ? [.. one.ParameterList.Parameters] : [];
                }
            }

            return [];
        }

        var owner = ((MemberAccessExpressionSyntax)handler).Expression;
        var methods = owner is IdentifierNameSyntax or MemberAccessExpressionSyntax ? index.Find(SourceIndex.SimpleName(owner), owner).Type?.Methods.Where(m => m.Identifier.ValueText == name).ToList() : null;
        return methods is [var single] ? [.. single.ParameterList.Parameters] : [];
    }

    /// <summary>app.Services.GetRequiredService&lt;T&gt;() and the like in the start itself.</summary>
    private void AddStart()
    {
        foreach (var body in setup.Reached.ToList())
        {
            foreach (var call in body.DescendantNodes(n => n == body || n is not (TypeDeclarationSyntax or LocalFunctionStatementSyntax)).OfType<InvocationExpressionSyntax>())
            {
                if (Required(call) is not { } need || call.Ancestors().OfType<LambdaExpressionSyntax>().Any(l => setup.Registrations.Exists(r => r.Factory == l)))
                {
                    continue;
                }

                var on = ((MemberAccessExpressionSyntax)call.Expression).Expression;
                var isRoot = on is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Services" or "ApplicationServices", Expression: IdentifierNameSyntax { Identifier.ValueText: var owner } } && RootPattern.IsMatch(owner)
                    && !call.Ancestors().OfType<LambdaExpressionSyntax>().Any(l => Parameters(l).Any(p => p.Identifier.ValueText == owner));
                All.Add(new Consumer("The start of the app", isRoot ? ServiceLifetimeKind.Singleton : null, [], [need with { IsKept = isRoot }], setup.WaysTo(call), need.Place) { IsRoot = isRoot });
            }
        }
    }

    [GeneratedRegex("^(?:app|host|application|webApp|webApplication)$")]
    private static partial Regex RootPattern { get; }

    // ------------------------------------------------------------ classes found by what they are

    private IEnumerable<SourceType> Classes() => index.TypeNames.Order(StringComparer.Ordinal).ToList().SelectMany(n => index.All(n))
        .Where(t => t.Declarations[0] is ClassDeclarationSyntax or RecordDeclarationSyntax && !t.Has(SyntaxKind.AbstractKeyword) && !t.Has(SyntaxKind.StaticKeyword));

    private void AddControllers()
    {
        var ways = setup.Calls.Where(c => c.Name is "AddControllers" or "AddControllersWithViews" or "AddMvc" or "AddMvcCore").SelectMany(c => c.Ways).ToList();
        foreach (var type in Classes().Where(t => EndpointAnalysis.IsController(t, index)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var family = index.Bases(type, out _, out _).Where(b => b.Declarations[0] is not InterfaceDeclarationSyntax).ToList();
            var (constructors, needs) = Class(type);
            var asked = needs.Concat(Inherited(type)).ToList();
            foreach (var method in family.SelectMany(b => b.Methods).Where(m => m.Modifiers.Any(SyntaxKind.PublicKeyword)))
            {
                asked.AddRange(method.ParameterList.Parameters.Where(p => p.AttributeLists.SelectMany(l => l.Attributes).Any(a => AuthReader.Name(a) is "FromServices" or "FromKeyedServices"))
                    .Select(p => Parameter(p, $"{type.Name}.{method.Identifier.ValueText}({p.Type} {p.Identifier.ValueText})", false)).OfType<Need>());
            }

            foreach (var attribute in family.SelectMany(b => b.Attributes.Concat(b.Methods.SelectMany(m => m.AttributeLists).SelectMany(l => l.Attributes))))
            {
                var filter = attribute.Name is GenericNameSyntax { TypeArgumentList.Arguments: [var one] } ? one
                    : (attribute.ArgumentList?.Arguments.FirstOrDefault()?.Expression as TypeOfExpressionSyntax)?.Type;
                if (filter is null)
                {
                    continue;
                }

                if (AuthReader.Name(attribute) == "ServiceFilter")
                {
                    asked.Add(new Need(types.Resolve(filter), null, false, false, Place($"[ServiceFilter] on {type.Name}", attribute)));
                }
                else if (AuthReader.Name(attribute) == "TypeFilter" && attribute.ArgumentList?.Arguments.Count is null or 1)
                {
                    AddClass(filter, ways, attribute);
                }
            }

            All.Add(new Consumer(type.Name, null, constructors, asked, ways, Place(type.Name, type.Declarations[0])));
        }
    }

    private void AddDerived(string from)
    {
        foreach (var type in Classes().Where(t => index.Bases(t, out _, out var outside) is not null && outside.Contains(from)))
        {
            AddClass(type, [Turns.Always], type.Declarations[0]);
        }
    }

    /// <summary>The handlers of MediatR and the validators of FluentValidation, which those find by themselves.</summary>
    private void AddHandlers()
    {
        var mediator = setup.Calls.Where(c => c.Name == "AddMediatR").SelectMany(c => c.Ways).ToList();
        var validators = setup.Calls.Where(c => c.Name.StartsWith("AddValidatorsFrom", StringComparison.Ordinal)).SelectMany(c => c.Ways).ToList();
        if (mediator.Count + validators.Count == 0)
        {
            return;
        }

        foreach (var type in Classes())
        {
            index.Bases(type, out _, out var outside);
            if (mediator.Count > 0 && outside.Any(o => o is "IRequestHandler" or "INotificationHandler" or "IStreamRequestHandler"))
            {
                AddClass(type, mediator, type.Declarations[0]);
            }
            else if (validators.Count > 0 && outside.Contains("AbstractValidator"))
            {
                AddClass(type, validators, type.Declarations[0]);
            }
        }
    }

    // ------------------------------------------------------------ Razor

    [GeneratedRegex(@"^[ \t\uFEFF]*@inject[ \t]+(?<type>[^\r\n;]+?)[ \t]+@?(?<name>\w+)[ \t]*;?[ \t]*\r?$", RegexOptions.Multiline)]
    private static partial Regex InjectPattern { get; }

    [GeneratedRegex(@"\[Inject(?:\(Key\s*=\s*(?<key>[^)]+)\))?\]\s*(?:(?:public|private|protected|internal|required)\s+)*(?<type>[\w.<>,? \t]+?)\s+(?<name>\w+)\s*\{\s*get")]
    private static partial Regex PropertyPattern { get; }

    private void AddRazor()
    {
        var hasComponents = host.IsBrowser || setup.Has("AddRazorComponents") || setup.Has("AddServerSideBlazor");
        var hasViews = setup.Has("AddRazorPages") || setup.Has("AddMvc") || setup.Has("AddControllersWithViews");
        var sources = new Dictionary<SourceFile, RazorSource>();
        foreach (var file in projects.SelectMany(p => p.Files).Where(f => !f.IsCode))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var isComponent = file.Path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase);
            // The server doesn't run what is made for the browser, unless it renders it first: that is for the browser's app to say.
            if (!(isComponent ? hasComponents : hasViews) || (!host.IsBrowser && file.Project.IsBrowser))
            {
                continue;
            }

            var source = Source(file);
            var folder = Path.GetDirectoryName(file.Path)!;
            var name = isComponent ? "_Imports.razor" : "_ViewImports.cshtml";
            var usings = source.Usings.Concat(file.Project.Files.Where(f => f != file && f.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && IsUnder(folder, Path.GetDirectoryName(f.Path)!)).SelectMany(f => Source(f).Usings)).ToList();
            var space = string.Join('.', new[] { file.Project.Name }.Concat(Path.GetRelativePath(file.Project.Folder, folder).Split(Path.DirectorySeparatorChar).Where(p => p != ".")));
            for (; space.Length > 0; space = space.Contains('.', StringComparison.Ordinal) ? space[..space.LastIndexOf('.')] : string.Empty)
            {
                usings.Add(space);
            }

            var needs = InjectPattern.Matches(source.Text).Concat(isComponent ? PropertyPattern.Matches(source.Text) : []).Select(m => InRazor(m, file, source.Text, usings)).OfType<Need>().ToList();
            var constructors = (IReadOnlyList<IReadOnlyList<Need>>)[];
            if (isComponent)
            {
                foreach (var part in index.All(Path.GetFileNameWithoutExtension(file.Name)).Where(t => t.Project == file.Project && t.Declarations.Any(d => d.SyntaxTree.FilePath.Equals(file.Path + ".cs", StringComparison.OrdinalIgnoreCase))))
                {
                    var (made, asked) = Class(part);
                    constructors = made;
                    needs.AddRange(asked.Concat(Inherited(part)).Concat(index.Bases(part, out _, out _).SelectMany(Properties)));
                }

                if (source.Inherits is not null && types.Resolve(source.Inherits, usings, file.Project).Type is { } parent)
                {
                    needs.AddRange(index.Bases(parent, out _, out _).SelectMany(b => Class(b).Needs.Concat(Properties(b))));
                }
            }

            if (needs.Count > 0 || constructors.Count > 0)
            {
                All.Add(new Consumer(file.Name, null, constructors, needs, [Turns.Always], new InjectionPlace(file.Name, file.Path, 1))
                {
                    Doubt = file.Project != host && shared.Contains(file.Project) ? $"{file.Project.Name} is also used by {(host.IsBrowser ? "an app on the server" : "an app that runs in the browser")}, and {file.Name} may only be shown there" : null,
                });
            }
        }

        RazorSource Source(SourceFile file)
        {
            if (!sources.TryGetValue(file, out var source))
            {
                sources[file] = source = new RazorSource(file);
            }

            return source;
        }
    }

    private static bool IsUnder(string folder, string parent) =>
        string.Equals(folder, parent, StringComparison.OrdinalIgnoreCase) || folder.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private Need? InRazor(Match match, SourceFile file, string text, List<string> usings)
    {
        var type = SyntaxFactory.ParseTypeName(match.Groups["type"].Value.Trim());
        if (type.ContainsDiagnostics || type.IsMissing)
        {
            return null;
        }

        var service = types.Resolve(type, usings, file.Project);
        // "@typeparam TItem" and "@inject IStore<TItem> Store".
        if (Regex.IsMatch(text, @"@typeparam[ \t]+\w+") && type.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Any(n => Regex.IsMatch(text, $@"@typeparam[ \t]+{Regex.Escape(n.Identifier.ValueText)}\b")))
        {
            return null;
        }

        var key = match.Groups["key"].Success ? setup.Key(SyntaxFactory.ParseExpression(match.Groups["key"].Value)) : null;
        var at = match.Groups["type"].Index;
        return new Need(service, key, false, false, new InjectionPlace($"{file.Name}: {service.Name} {match.Groups["name"].Value}", file.Path, text.AsSpan(0, at).Count('\n') + 1));
    }

    private IEnumerable<Need> Properties(SourceType type) => type.Declarations.SelectMany(d => d.Members).OfType<PropertyDeclarationSyntax>()
        .Select(p => (Property: p, Inject: p.AttributeLists.SelectMany(l => l.Attributes).FirstOrDefault(a => AuthReader.Name(a) == "Inject"))).Where(p => p.Inject is not null)
        .Select(p => new Need(types.Resolve(p.Property.Type), p.Inject!.ArgumentList?.Arguments.FirstOrDefault()?.Expression is { } key ? setup.Key(key) : null, false, false, Place($"{type.Name}.{p.Property.Identifier.ValueText}", p.Property)))
        .Where(n => !n.Service.HasParameter);

    // ------------------------------------------------------------ places

    public static InjectionPlace Place(string text, SyntaxNode node)
    {
        var token = node switch
        {
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member } => member.Name.Identifier,
            TypeDeclarationSyntax type => type.Identifier,
            PropertyDeclarationSyntax property => property.Identifier,
            ParameterSyntax parameter => parameter.Identifier,
            _ => node.GetFirstToken(),
        };
        return new InjectionPlace(text, node.SyntaxTree.FilePath, token.GetLocation().GetLineSpan().StartLinePosition.Line + 1);
    }
}
