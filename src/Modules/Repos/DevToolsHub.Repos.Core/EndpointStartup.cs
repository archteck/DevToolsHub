using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DevToolsHub.Repos.Core;

/// <summary>
/// Where endpoints are mapped: the app, a group, or one endpoint. What is asked of a group later in the code also
/// covers what it already has, as in ASP.NET Core, so the facts are only read at the end.
/// </summary>
internal sealed class RouteNode(RouteNode? parent, string prefix, IReadOnlyList<string> conditions)
{
    public RouteNode? Parent { get; } = parent;

    public string Prefix { get; } = prefix;

    /// <summary>The ifs around the code that made it.</summary>
    public IReadOnlyList<string> Conditions { get; } = conditions;

    public List<AuthFact> Facts { get; } = [];

    public List<string> Notes { get; } = [];

    /// <summary>An endpoint, not something to map more on.</summary>
    public bool IsEndpoint { get; init; }

    public bool IsApp => Parent is null && !IsLost;

    /// <summary>The code that hands it over couldn't be followed: its groups and their rules aren't known.</summary>
    public bool IsLost { get; init; }

    public IEnumerable<RouteNode> Chain
    {
        get
        {
            for (var node = this; node is not null; node = node.Parent)
            {
                yield return node;
            }
        }
    }

    public IEnumerable<AuthFact> AllFacts => Chain.SelectMany(n => n.Facts);

    public string Route => Join(Chain.Reverse().Select(n => n.Prefix));

    public static string Join(IEnumerable<string> parts) =>
        "/" + string.Join('/', parts.Select(p => p.Trim('/')).Where(p => p.Length > 0));
}

internal enum MapKind
{
    Handler,
    Controllers,
    ControllerRoute,
    RazorPages,
    RazorComponents,
    BlazorHub,
    FallbackPage,
    Hub,
    Grpc,
    Other,
}

/// <summary>A call that maps something: its node has the rules, <paramref name="Call"/> the code.</summary>
internal sealed record Mapping(MapKind Kind, RouteNode Node, string Method, string Name, InvocationExpressionSyntax Call)
{
    /// <summary>The type of MapHub&lt;T&gt;, MapGrpcService&lt;T&gt; or MapRazorComponents&lt;T&gt;.</summary>
    public TypeSyntax? Type { get; init; }

    public ExpressionSyntax? Handler { get; init; }

    /// <summary>The handler's method, when it isn't a lambda.</summary>
    public MethodDeclarationSyntax? HandlerMethod { get; init; }

    public LocalFunctionStatementSyntax? HandlerFunction { get; init; }

    /// <summary>MapRazorComponents: the types given to AddAdditionalAssemblies; null in the list when one can't be read.</summary>
    public List<TypeSyntax?> MoreAssemblies { get; } = [];

    public string? Area { get; init; }
}

/// <summary>AuthorizeFolder, AllowAnonymousToPage and the like.</summary>
internal sealed record PageRule(bool IsFolder, string? Area, string? Path, AuthFact Fact);

/// <summary>
/// Follows the start of an app through the source (Program.cs or Startup, and the methods they call) as far as it
/// maps endpoints and sets who may call them. Nothing runs: values are only followed when they are plain to see.
/// </summary>
internal sealed partial class EndpointStartup
{
    private const int MaxDepth = 40;

    // Only change documentation, limits or caching.
    private static readonly HashSet<string> s_neutral = new(StringComparer.Ordinal)
    {
        "WithName", "WithDisplayName", "WithDescription", "WithSummary", "WithTags", "WithGroupName", "WithOpenApi", "WithOrder",
        "Produces", "ProducesProblem", "ProducesValidationProblem", "Accepts", "ExcludeFromDescription", "DisableAntiforgery",
        "WithRequestTimeout", "DisableRequestTimeout", "RequireRateLimiting", "DisableRateLimiting", "RequireCors", "RequireHost",
        "CacheOutput", "WithHttpLogging", "DisableHttpMetrics", "DisableValidation", "WithFormOptions", "WithFormMappingOptions",
        "AddInteractiveServerRenderMode", "AddInteractiveWebAssemblyRenderMode", "WithStaticAssets", "AddOpenApiOperationTransformer",
        "WithApiVersionSet", "HasApiVersion", "HasDeprecatedApiVersion", "MapToApiVersion", "IsApiVersionNeutral", "ReportApiVersions",
    };

    private static readonly Dictionary<string, string> s_verbs = new(StringComparer.Ordinal)
    {
        ["MapGet"] = "GET", ["MapPost"] = "POST", ["MapPut"] = "PUT", ["MapDelete"] = "DELETE", ["MapPatch"] = "PATCH", ["MapMethods"] = "", ["Map"] = "ANY",
        ["MapFallback"] = "ANY",
    };

    // Names that surely map endpoints, whatever they are called on.
    private static readonly HashSet<string> s_maps = new(StringComparer.Ordinal)
    {
        "MapGet", "MapPost", "MapPut", "MapDelete", "MapPatch", "MapMethods", "MapGroup", "MapFallback", "MapControllers", "MapControllerRoute",
        "MapAreaControllerRoute", "MapDefaultControllerRoute", "MapRazorPages", "MapRazorComponents", "MapBlazorHub", "MapFallbackToPage",
        "MapFallbackToAreaPage", "MapFallbackToFile", "MapFallbackToController", "MapHub", "MapGrpcService", "MapHealthChecks", "MapOpenApi", "MapIdentityApi",
        "MapReverseProxy", "MapDynamicControllerRoute", "MapDynamicPageRoute",
    };

    private static readonly HashSet<string> s_routeTypes = new(StringComparer.Ordinal)
    {
        "IEndpointRouteBuilder", "WebApplication", "RouteGroupBuilder", "IApplicationBuilder",
    };

    private static readonly HashSet<string> s_setupTypes = new(StringComparer.Ordinal)
    {
        "IServiceCollection", "WebApplicationBuilder", "IHostApplicationBuilder", "IMvcBuilder", "IMvcCoreBuilder", "IHostBuilder", "IWebHostBuilder",
        "AuthorizationOptions", "AuthorizationBuilder", "MvcOptions", "RazorPagesOptions",
    };

    private readonly EndpointProject _host;
    private readonly SourceIndex _index;
    private readonly List<SourceFile> _files;
    private readonly CancellationToken _cancellationToken;
    private readonly Dictionary<string, List<MethodDeclarationSyntax>> _methods = new(StringComparer.Ordinal);
    private readonly HashSet<SyntaxNode> _seenCalls = [];
    private readonly HashSet<SyntaxNode> _ranMethods = [];
    private readonly Dictionary<(SyntaxNode Method, string Conditions), object?> _plainRuns = [];
    private readonly List<SyntaxNode> _stack = [];
    private readonly Queue<string> _startups = new();
    private List<string> _conditions = [];
    private string? _unreached;
    private bool _usesAuthorization;

    [GeneratedRegex(@"\bMap[A-Z(]|Authoriz|AllowAnonymous|\bFilters\b|\bConventions\b|IEndpointRouteBuilder|RouteGroupBuilder|IApplicationBuilder|WebApplication|IServiceCollection|IHostApplicationBuilder|IMvcBuilder|IMvcCoreBuilder|WebHostBuilder|IHostBuilder|UseStartup")]
    private static partial Regex WantedPattern { get; }

    public EndpointStartup(EndpointProject host, IReadOnlyList<EndpointProject> projects, SourceIndex index, CancellationToken cancellationToken)
    {
        _host = host;
        _index = index;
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

    public List<Mapping> Mappings { get; } = [];

    public PolicyBook Policies { get; } = new();

    /// <summary>Filters and conventions for every controller and Razor Page.</summary>
    public List<AuthFact> MvcFacts { get; } = [];

    public List<PageRule> PageRules { get; } = [];

    public List<string> Notices { get; } = [];

    public void Run()
    {
        foreach (var file in _files.Where(f => f.Project == _host).ToList())
        {
            var statements = file.Root.Members.OfType<GlobalStatementSyntax>().Select(g => g.Statement).ToList();
            if (statements.Count > 0)
            {
                RunBlock(statements, new Scope(null, _conditions.Count));
            }
            else if (EndpointProject.Main(file) is { } main)
            {
                Call(main, [], null);
            }
        }

        while (_startups.TryDequeue(out var name))
        {
            foreach (var type in _index.All(name))
            {
                foreach (var part in (string[])["ConfigureServices", "Configure"])
                {
                    if (type.Methods.FirstOrDefault(m => m.Identifier.ValueText == part) is { } method)
                    {
                        var arguments = method.ParameterList.Parameters.Select(p => SourceIndex.SimpleName(p.Type) is "IApplicationBuilder" or "WebApplication"
                            ? (object?)new RouteNode(null, string.Empty, []) : null).ToList();
                        Call(method, arguments, null);
                    }
                }
            }
        }

        RunTheRest();
        if (Policies.HasFallback && !_usesAuthorization && !_files.Exists(f => f.Text.Contains("WebApplication", StringComparison.Ordinal)))
        {
            // WebApplication adds the middleware by itself; Startup doesn't, and then no fallback policy runs.
            Policies.FallbackProblem = "no call to UseAuthorization() was found";
        }
    }

    /// <summary>
    /// Code that maps endpoints or sets rules and that nothing seems to call (it may be found by reflection, or by a
    /// package): its endpoints are listed all the same, without trusting what is around them.
    /// </summary>
    private void RunTheRest()
    {
        // The ones that others of them call go last: by then those calls have been followed.
        var rest = _methods.Values.SelectMany(m => m).Where(m => !_ranMethods.Contains(m) && (m.Body is not null || m.ExpressionBody is not null)).ToList();
        var called = rest.SelectMany(m => m.DescendantNodes().OfType<InvocationExpressionSyntax>().Select(c => SourceIndex.SimpleName(c.Expression))
            .Where(n => n != m.Identifier.ValueText)).ToHashSet(StringComparer.Ordinal);
        foreach (var method in rest.OrderBy(m => called.Contains(m.Identifier.ValueText)))
        {
            var types = method.ParameterList.Parameters.Select(p => SourceIndex.SimpleName(p.Type)).ToList();
            if (_ranMethods.Contains(method) || !types.Exists(t => s_routeTypes.Contains(t) || s_setupTypes.Contains(t)))
            {
                continue;
            }

            var owner = (method.Parent as TypeDeclarationSyntax)?.Identifier.ValueText;
            _unreached = $"no call to {(owner is null ? string.Empty : owner + ".")}{method.Identifier.ValueText}() was found";
            Call(method, [], null);
        }

        foreach (var call in _files.SelectMany(f => f.Root.DescendantNodes()).OfType<InvocationExpressionSyntax>())
        {
            if (!_seenCalls.Contains(call) && call.Expression is MemberAccessExpressionSyntax or MemberBindingExpressionSyntax
                && s_maps.Contains(call.Expression is MemberBindingExpressionSyntax bound ? SourceIndex.SimpleName(bound.Name) : SourceIndex.SimpleName(call.Expression)))
            {
                // The outermost call of the chain has the rules added after it.
                var chain = call;
                while (chain.Parent is MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax next } link && link.Expression == chain)
                {
                    chain = next;
                }

                _unreached = "the code that maps it couldn't be followed";
                Eval(chain, new Scope(null, 0));
            }
        }

        _unreached = null;
    }

    // ------------------------------------------------------------ statements

    /// <summary>The names a piece of code sees.</summary>
    private sealed class Scope(Scope? parent, int depth)
    {
        private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);

        /// <summary>How many ifs were around when it began.</summary>
        public int Depth { get; } = depth;

        public Dictionary<string, LocalFunctionStatementSyntax> Functions { get; } = new(StringComparer.Ordinal);

        public Scope? Parent { get; } = parent;

        public Return? Returns { get; init; } = parent?.Returns;

        public bool TryGet(string name, out object? value)
        {
            for (var scope = this; scope is not null; scope = scope.Parent)
            {
                if (scope._values.TryGetValue(name, out value))
                {
                    return true;
                }
            }

            value = null;
            return false;
        }

        public void Declare(string name, object? value) => _values[name] = value;

        /// <summary>The scope that has the name, or null.</summary>
        public Scope? Owner(string name) => _values.ContainsKey(name) ? this : Parent?.Owner(name);

        public (LocalFunctionStatementSyntax Function, Scope Scope)? Function(string name) =>
            Functions.TryGetValue(name, out var function) ? (function, this) : Parent?.Function(name);
    }

    private sealed class Return
    {
        public List<object?> Values { get; } = [];
    }

    /// <summary>What WebApplication.CreateBuilder gives: Build() makes the app.</summary>
    private sealed class AppBuilder
    {
        public static AppBuilder Instance { get; } = new();
    }

    /// <summary>An object of a type of the solution.</summary>
    private sealed record Instance(SourceType Type);

    /// <summary>The variable of a foreach: every implementation has its turn.</summary>
    private sealed class EachOf
    {
        public static EachOf Value { get; } = new();
    }

    private sealed record Lambda(AnonymousFunctionExpressionSyntax Syntax, Scope Scope);

    private void RunBlock(IEnumerable<StatementSyntax> statements, Scope scope)
    {
        var list = statements.ToList();
        foreach (var function in list.OfType<LocalFunctionStatementSyntax>())
        {
            scope.Functions[function.Identifier.ValueText] = function;
        }

        var before = _conditions;
        foreach (var statement in list)
        {
            Run(statement, scope);
            if (statement is IfStatementSyntax { Else: null } guard && EndsInReturn(guard.Statement))
            {
                _conditions = [.. _conditions, Not(guard.Condition)];
            }
        }

        _conditions = before;
    }

    private static bool EndsInReturn(StatementSyntax statement) =>
        statement is ReturnStatementSyntax or BreakStatementSyntax or ContinueStatementSyntax || (statement is BlockSyntax { Statements: [.., var last] } && EndsInReturn(last));

    private static string Not(ExpressionSyntax condition) =>
        condition is PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression } not ? AuthReader.Flat(not.Operand.ToString())
        : condition is BinaryExpressionSyntax or IsPatternExpressionSyntax ? $"!({AuthReader.Flat(condition.ToString())})" : "!" + AuthReader.Flat(condition.ToString());

    private void When(string condition, Action run)
    {
        var before = _conditions;
        _conditions = [.. before, condition];
        run();
        _conditions = before;
    }

    private void Run(StatementSyntax? statement, Scope scope)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        switch (statement)
        {
            case null or LocalFunctionStatementSyntax:
                break;
            case BlockSyntax block:
                RunBlock(block.Statements, new Scope(scope, _conditions.Count));
                break;
            case LocalDeclarationStatementSyntax local:
                Declare(local.Declaration, scope);
                break;
            case ExpressionStatementSyntax expression:
                Eval(expression.Expression, scope);
                break;
            case IfStatementSyntax branch:
                Eval(branch.Condition, scope);
                When(AuthReader.Flat(branch.Condition.ToString()), () => Run(branch.Statement, scope));
                if (branch.Else is { } other)
                {
                    When(Not(branch.Condition), () => Run(other.Statement, scope));
                }

                break;
            case ReturnStatementSyntax back:
                scope.Returns?.Values.Add(back.Expression is null ? null : Eval(back.Expression, scope));
                break;
            case UsingStatementSyntax use:
                if (use.Declaration is not null)
                {
                    Declare(use.Declaration, scope);
                }

                Run(use.Statement, scope);
                break;
            case TryStatementSyntax attempt:
                Run(attempt.Block, scope);
                foreach (var handler in attempt.Catches)
                {
                    When("an exception is caught", () => Run(handler.Block, scope));
                }

                Run(attempt.Finally?.Block, scope);
                break;
            case SwitchStatementSyntax choice:
                Eval(choice.Expression, scope);
                foreach (var section in choice.Sections)
                {
                    When($"{AuthReader.Flat(choice.Expression.ToString())} is {AuthReader.Flat(string.Join(" ", section.Labels))}", () => RunBlock(section.Statements, new Scope(scope, _conditions.Count)));
                }

                break;
            case CommonForEachStatementSyntax each:
                Eval(each.Expression, scope);
                var loop = new Scope(scope, _conditions.Count);
                if (each is ForEachStatementSyntax { Identifier.ValueText: var item })
                {
                    loop.Declare(item, EachOf.Value);
                }

                Run(each.Statement, loop);
                break;
            default:
                foreach (var child in statement.ChildNodes())
                {
                    if (child is StatementSyntax inner)
                    {
                        Run(inner, scope);
                    }
                    else if (child is ExpressionSyntax value)
                    {
                        Eval(value, scope);
                    }
                    else if (child is VariableDeclarationSyntax declaration)
                    {
                        Declare(declaration, scope);
                    }
                }

                break;
        }
    }

    private void Declare(VariableDeclarationSyntax declaration, Scope scope)
    {
        foreach (var variable in declaration.Variables)
        {
            var value = variable.Initializer is null ? null
                : variable.Initializer.Value is ImplicitObjectCreationExpressionSyntax ? Made(declaration.Type) : Eval(variable.Initializer.Value, scope);
            if (value is null && variable.Initializer is not null && s_routeTypes.Contains(SourceIndex.SimpleName(declaration.Type)))
            {
                value = Lost($"\"{variable.Identifier.ValueText}\" couldn't be followed");
            }

            scope.Declare(variable.Identifier.ValueText, value);
        }
    }

    private Instance? Made(TypeSyntax type) => _index.Find(SourceIndex.SimpleName(type), type).Type is { } found ? new Instance(found) : null;

    private RouteNode Lost(string why, RouteNode? parent = null)
    {
        var node = new RouteNode(parent, string.Empty, _conditions) { IsLost = true };
        node.Facts.Add(new AuthFact(AuthFactKind.Unclear, $"{char.ToUpperInvariant(why[0])}{why[1..]}, so the rules around it aren't known"));
        return node;
    }

    // ------------------------------------------------------------ expressions

    private string? Text(ExpressionSyntax expression, Scope scope) =>
        _index.Text(expression, name => scope.TryGet(name, out var value) ? value as string : null);

    /// <summary>What an expression gives, when it matters here: a <see cref="RouteNode"/>, the app's builder, a lambda or a text. Null for all else.</summary>
    private object? Eval(ExpressionSyntax? expression, Scope scope)
    {
        switch (expression)
        {
            case null or LiteralExpressionSyntax { RawKind: not (int)SyntaxKind.StringLiteralExpression }:
                return null;
            case IdentifierNameSyntax name:
                return scope.TryGet(name.Identifier.ValueText, out var known) ? known : Text(name, scope);
            case ParenthesizedExpressionSyntax inner:
                return Eval(inner.Expression, scope);
            case AwaitExpressionSyntax waited:
                return Eval(waited.Expression, scope);
            case CastExpressionSyntax cast:
                return Eval(cast.Expression, scope);
            case PostfixUnaryExpressionSyntax bang when bang.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                return Eval(bang.Operand, scope);
            case AnonymousFunctionExpressionSyntax function:
                return new Lambda(function, scope);
            case AssignmentExpressionSyntax assignment:
                return Assign(assignment, scope);
            case InvocationExpressionSyntax call:
                return Invoke(call, scope);
            case ObjectCreationExpressionSyntax { Initializer: null } made when Made(made.Type) is { } instance:
                foreach (var argument in made.ArgumentList?.Arguments ?? [])
                {
                    Eval(argument.Expression, scope);
                }

                return instance;
            case ConditionalExpressionSyntax choice:
                Eval(choice.Condition, scope);
                object? yes = null, no = null;
                When(AuthReader.Flat(choice.Condition.ToString()), () => yes = Eval(choice.WhenTrue, scope));
                When(Not(choice.Condition), () => no = Eval(choice.WhenFalse, scope));
                return ReferenceEquals(yes, no) || Equals(yes, no) ? yes : yes is RouteNode || no is RouteNode ? Lost("one of two values is used") : null;
            case MemberAccessExpressionSyntax member:
                Eval(member.Expression, scope);
                return Text(member, scope);
            case BinaryExpressionSyntax or InterpolatedStringExpressionSyntax or LiteralExpressionSyntax:
                if (Text(expression, scope) is { } text)
                {
                    return text;
                }

                break;
        }

        foreach (var child in expression.ChildNodes().SelectMany(c => c is ExpressionSyntax ? [c] : c.DescendantNodes(n => n is not ExpressionSyntax)).OfType<ExpressionSyntax>())
        {
            if (Eval(child, scope) is Lambda lambda)
            {
                Walk(lambda);
            }
        }

        return null;
    }

    private object? Assign(AssignmentExpressionSyntax assignment, Scope scope)
    {
        var target = SourceIndex.SimpleName(assignment.Left);
        if (assignment.Left is MemberAccessExpressionSyntax or IdentifierNameSyntax && target is "FallbackPolicy" or "DefaultPolicy" && !scope.TryGet(target, out _))
        {
            SetPolicy(target == "FallbackPolicy", assignment.Right);
            return null;
        }

        if (target is "RootDirectory")
        {
            Notices.Add("The folder of the Razor Pages is changed in code: their routes may be different.");
        }

        var value = Eval(assignment.Right, scope);
        if (assignment.Left is IdentifierNameSyntax name && scope.Owner(name.Identifier.ValueText) is { } owner)
        {
            // Set again inside an if: which value it has afterwards isn't known.
            owner.Declare(name.Identifier.ValueText, _conditions.Count > owner.Depth && value is RouteNode
                ? Lost($"\"{name.Identifier.ValueText}\" is set in more than one place") : _conditions.Count > owner.Depth || !assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) ? null : value);
        }

        if (value is Lambda lambda)
        {
            Walk(lambda);
        }

        return value;
    }

    private string? Doubt => _unreached ?? (_conditions.Count > 0 ? "it is only set when " + string.Join(" and ", _conditions) : null);

    private void SetPolicy(bool fallback, ExpressionSyntax policy)
    {
        if (fallback)
        {
            Policies.SetFallback(AuthReader.Policy(policy), Doubt);
        }
        else
        {
            Policies.SetDefault(AuthReader.Policy(policy), Doubt);
        }
    }

    /// <summary>Runs a lambda given to a method that isn't known: the options of AddAuthorization, for one.</summary>
    private void Walk(Lambda lambda, object? first = null)
    {
        if (_stack.Contains(lambda.Syntax) || _stack.Count > MaxDepth)
        {
            return;
        }

        _stack.Add(lambda.Syntax);
        var scope = new Scope(lambda.Scope, _conditions.Count) { Returns = new Return() };
        var parameters = Parameters(lambda.Syntax);
        for (var i = 0; i < parameters.Count; i++)
        {
            scope.Declare(parameters[i].Identifier.ValueText, i == 0 ? first : null);
        }

        if (lambda.Syntax.Block is { } block)
        {
            RunBlock(block.Statements, scope);
        }
        else
        {
            Eval(lambda.Syntax.ExpressionBody, scope);
        }

        _stack.RemoveAt(_stack.Count - 1);
    }

    private static List<ParameterSyntax> Parameters(AnonymousFunctionExpressionSyntax lambda) => lambda switch
    {
        SimpleLambdaExpressionSyntax simple => [simple.Parameter],
        ParenthesizedLambdaExpressionSyntax full => [.. full.ParameterList.Parameters],
        AnonymousMethodExpressionSyntax { ParameterList: { } list } => [.. list.Parameters],
        _ => [],
    };

    // ------------------------------------------------------------ calls

    private void AddFact(RouteNode node, AuthFact fact) => node.Facts.Add(Conditional(node) is { } condition ? fact.OnlyWhen(condition) : fact);

    /// <summary>The ifs around this code that weren't around when the node was made.</summary>
    private string? Conditional(RouteNode node)
    {
        var same = node.Conditions.Zip(_conditions).TakeWhile(p => p.First == p.Second).Count();
        return _conditions.Count > same ? string.Join(" and ", _conditions.Skip(same)) : null;
    }

    private object? Invoke(InvocationExpressionSyntax call, Scope scope)
    {
        var name = SourceIndex.SimpleName(call.Expression);
        var target = (call.Expression as MemberAccessExpressionSyntax)?.Expression;
        var arguments = call.ArgumentList.Arguments;
        if (call.Expression is MemberBindingExpressionSyntax binding)
        {
            // "app?.MapGet(...)".
            name = SourceIndex.SimpleName(binding.Name);
            target = call.Ancestors().OfType<ConditionalAccessExpressionSyntax>().First().Expression;
        }

        if (name is "nameof" or "AddCors" or "AddRateLimiter" or "AddOutputCache")
        {
            // Their policies have the same method names and nothing to do with who may call.
            return target is null ? Text(call, scope) : Eval(target, scope);
        }

        if (target is null && call.Expression is IdentifierNameSyntax && scope.Function(name) is { } local)
        {
            return Call(local.Function, [.. arguments.Select(a => Eval(a.Expression, scope))], local.Scope);
        }

        var on = Eval(target, scope);
        if (Settings(name, call, scope))
        {
            return on;
        }

        if (target is not null && SourceIndex.SimpleName(target) == "WebApplication")
        {
            return name == "Create" ? new RouteNode(null, string.Empty, _conditions) : name.StartsWith("Create", StringComparison.Ordinal) ? AppBuilder.Instance : null;
        }

        if (name == "Build" && on is AppBuilder)
        {
            return new RouteNode(null, string.Empty, _conditions);
        }

        if (on is not RouteNode && s_maps.Contains(name) && target is not null)
        {
            on = Lost(_unreached ?? $"\"{AuthReader.Flat(target.ToString())}\" couldn't be followed");
        }

        if (on is RouteNode node)
        {
            _seenCalls.Add(call);
            if (Map(node, name, call, scope) is { } mapped)
            {
                return mapped;
            }

            if (Rule(node, name, call, scope))
            {
                return node;
            }
        }

        // A method of the solution.
        var values = arguments.Select(a => Eval(a.Expression, scope)).ToList();
        var methods = Resolve(call, name, target, on, values, scope);
        if (methods.Count > 0)
        {
            object? result = null;
            // Which of them runs isn't known, unless it's a loop over all of them: what one does can't count for sure.
            var isSure = methods.Count == 1 || on is EachOf;
            if (!isSure && on is RouteNode { IsApp: false } changed)
            {
                AddFact(changed, new AuthFact(AuthFactKind.Unclear, $"More than one method is called {name}()"));
            }

            foreach (var method in methods)
            {
                var isExtension = IsExtension(method) && target is not null && !NamesType(target, scope);
                var bound = Bind(method, call, isExtension, on, values);
                if (!isSure)
                {
                    bound = [.. bound.Select(v => v is RouteNode given ? Lost($"more than one method is called {name}()", given) : v)];
                }

                var one = Call(method, bound, null);
                result = method == methods[0] ? one : ReferenceEquals(one, result) ? result : one is RouteNode || result is RouteNode ? Lost($"more than one method is called {name}()") : null;
            }

            if (on is RouteNode kept && result is null && methods[0].ReturnType is not PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword })
            {
                return Lost($"what {name}() returns couldn't be followed", kept);
            }

            return result ?? (on is AppBuilder ? on : null);
        }

        // A method of .NET or a package.
        foreach (var lambda in values.OfType<Lambda>())
        {
            // app.UseEndpoints(endpoints => ...) hands over the app; UseWhen and MapWhen hand over a branch of it.
            Walk(lambda, on is RouteNode app && name == "UseEndpoints" ? app : on is RouteNode branch && name is "UseWhen" or "MapWhen" ? Lost("requests take a branch of the pipeline", (RouteNode)on!) : null);
        }

        if (on is RouteNode unknown)
        {
            if (name.Length > 3 && name.StartsWith("Map", StringComparison.Ordinal) && char.IsUpper(name[3]) && !unknown.IsEndpoint)
            {
                return AddOther(unknown, name, call, scope);
            }

            if (!unknown.IsApp && !name.StartsWith("Use", StringComparison.Ordinal))
            {
                AddFact(unknown, new AuthFact(AuthFactKind.Unclear, $"{name}() comes from a package and may change who can call it"));
            }

            return unknown;
        }

        return on;
    }

    /// <summary>"Orders.Map(...)" where Orders is a type, not a variable or a property of one.</summary>
    private bool NamesType(ExpressionSyntax target, Scope scope)
    {
        var first = target;
        while (first is MemberAccessExpressionSyntax member)
        {
            first = member.Expression;
        }

        return first is IdentifierNameSyntax name && !scope.TryGet(name.Identifier.ValueText, out _) && _index.All(SourceIndex.SimpleName(target)).Count > 0;
    }

    private static bool IsExtension(MethodDeclarationSyntax method) => method.ParameterList.Parameters is [var first, ..] && first.Modifiers.Any(SyntaxKind.ThisKeyword);

    /// <summary>The methods of the solution a call can mean. More than one when an interface has more than one implementation.</summary>
    private List<MethodDeclarationSyntax> Resolve(InvocationExpressionSyntax call, string name, ExpressionSyntax? target, object? on, List<object?> values, Scope scope)
    {
        var count = values.Count;
        if (target is null)
        {
            var owner = call.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
            var own = owner is null ? [] : _index.All(owner.Identifier.ValueText).Where(t => t.Declarations.Contains(owner))
                .SelectMany(t => _index.Bases(t, out _, out _)).SelectMany(t => t.Methods).Where(m => m.Identifier.ValueText == name && Fits(m, count)).ToList();
            return own.Count > 0 ? own[..1] : [.. (_methods.GetValueOrDefault(name) ?? []).Where(m => !IsExtension(m) && m.Modifiers.Any(SyntaxKind.StaticKeyword) && Fits(m, count) && Takes(m)).Take(2)];
        }

        if (NamesType(target, scope))
        {
            var type = _index.Find(SourceIndex.SimpleName(target), target).Type;
            return type is null ? [] : [.. _index.Bases(type, out _, out _).SelectMany(t => t.Methods).Where(m => m.Identifier.ValueText == name && Fits(m, count)).Take(1)];
        }

        if (!_methods.TryGetValue(name, out var same))
        {
            return [];
        }

        var extensions = same.Where(m => IsExtension(m) && Fits(m, count + 1)).ToList();
        if (extensions.Count > 0)
        {
            var isRoute = on is RouteNode;
            var fitting = extensions.Where(m => SourceIndex.SimpleName(m.ParameterList.Parameters[0].Type) is var type
                && (isRoute ? !s_setupTypes.Contains(type) : !s_routeTypes.Contains(type))).ToList();
            fitting = fitting.Count > 0 ? fitting : isRoute ? [] : extensions;
            if (isRoute && fitting.Count > 1)
            {
                Narrow(fitting, m => SourceIndex.SimpleName(m.ParameterList.Parameters[0].Type) is "RouteHandlerBuilder" or "IEndpointConventionBuilder" == ((RouteNode)on!).IsEndpoint);
            }

            Narrow(fitting, m => _index.Sees(call, SourceIndex.NamespaceOf(m)));
            return fitting;
        }

        if (on is Instance { Type: var made })
        {
            return [.. _index.Bases(made, out _, out _).SelectMany(t => t.Methods).Where(m => m.Identifier.ValueText == name && Fits(m, count)).Take(1)];
        }

        // An object's method: only the ones that are handed what endpoints or rules are made with.
        return on is RouteNode ? [] : [.. same.Where(m => !IsExtension(m) && !m.Modifiers.Any(SyntaxKind.StaticKeyword) && (m.Body is not null || m.ExpressionBody is not null)
            && Fits(m, count) && Takes(m) && IsGiven(m, Bind(m, call, false, null, values)))];
    }

    private static void Narrow(List<MethodDeclarationSyntax> methods, Func<MethodDeclarationSyntax, bool> fits)
    {
        if (methods.Count > 1 && methods.Exists(m => fits(m)))
        {
            methods.RemoveAll(m => !fits(m));
        }
    }

    /// <summary>The arguments can be what the parameters ask for: another method of the same name isn't this one.</summary>
    private static bool IsGiven(MethodDeclarationSyntax method, List<object?> values) =>
        method.ParameterList.Parameters.Zip(values).All(p => SourceIndex.SimpleName(p.First.Type) is var type
            && (s_routeTypes.Contains(type) ? p.Second is RouteNode : !s_setupTypes.Contains(type) || p.Second is null or AppBuilder));

    private static bool Takes(MethodDeclarationSyntax method) =>
        method.ParameterList.Parameters.Any(p => SourceIndex.SimpleName(p.Type) is var type && (s_routeTypes.Contains(type) || s_setupTypes.Contains(type)));

    private static bool Fits(MethodDeclarationSyntax method, int count)
    {
        var parameters = method.ParameterList.Parameters;
        var open = parameters is [.., var last] && last.Modifiers.Any(SyntaxKind.ParamsKeyword);
        return count >= parameters.Count(p => p.Default is null) - (open ? 1 : 0) && (open || count <= parameters.Count);
    }

    private static List<object?> Bind(MethodDeclarationSyntax method, InvocationExpressionSyntax call, bool isExtension, object? on, List<object?> values)
    {
        var parameters = method.ParameterList.Parameters;
        var bound = new List<object?>(new object?[parameters.Count]);
        var next = 0;
        if (isExtension)
        {
            bound[next++] = on;
        }

        for (var i = 0; i < values.Count; i++)
        {
            var at = call.ArgumentList.Arguments[i].NameColon is { } named
                ? parameters.IndexOf(p => p.Identifier.ValueText == named.Name.Identifier.ValueText)
                : next++;
            if (at >= 0 && at < bound.Count)
            {
                bound[at] = values[i];
            }
        }

        return bound;
    }

    /// <summary>Runs a method (or local function) of the solution; gives what it returns.</summary>
    private object? Call(SyntaxNode method, List<object?> arguments, Scope? outer)
    {
        if (_stack.Contains(method) || _stack.Count > MaxDepth)
        {
            return null;
        }

        var (list, body, arrow) = method switch
        {
            MethodDeclarationSyntax m => (m.ParameterList, m.Body, m.ExpressionBody),
            LocalFunctionStatementSyntax f => (f.ParameterList, f.Body, f.ExpressionBody),
            _ => throw new ArgumentException("Not a method.", nameof(method)),
        };
        var isPlain = !arguments.Exists(a => a is RouteNode or Lambda or string);
        var key = (method, string.Join('\n', _conditions) + '\n' + _unreached);
        if (isPlain && _plainRuns.TryGetValue(key, out var before))
        {
            return before;
        }

        _ranMethods.Add(method);
        _stack.Add(method);
        var returns = new Return();
        var scope = new Scope(outer, _conditions.Count) { Returns = returns };
        for (var i = 0; i < list.Parameters.Count; i++)
        {
            var parameter = list.Parameters[i];
            var value = i < arguments.Count ? arguments[i] : null;
            var type = SourceIndex.SimpleName(parameter.Type);
            if (value is null && s_routeTypes.Contains(type))
            {
                value = Lost(_unreached ?? $"the \"{parameter.Identifier.ValueText}\" given to {(method as MethodDeclarationSyntax)?.Identifier.ValueText ?? "a local function"}() couldn't be followed");
            }
            else if (value is null && type is "WebApplicationBuilder")
            {
                value = AppBuilder.Instance;
            }
            else if (value is null && parameter.Default is { } preset)
            {
                value = _index.Text(preset.Value);
            }

            scope.Declare(parameter.Identifier.ValueText, value);
        }

        if (body is not null)
        {
            RunBlock(body.Statements, scope);
        }
        else if (arrow is not null)
        {
            returns.Values.Add(Eval(arrow.Expression, scope));
        }

        _stack.RemoveAt(_stack.Count - 1);
        var results = returns.Values.Distinct().ToList();
        var result = results.Count == 1 ? results[0] : results.Exists(r => r is RouteNode) ? Lost("a method returns one of two values") : null;
        if (isPlain)
        {
            _plainRuns[key] = result;
        }

        return result;
    }

    // ------------------------------------------------------------ rules of the app

    /// <summary>Calls that set the rules of the whole app. True when the call was one.</summary>
    private bool Settings(string name, InvocationExpressionSyntax call, Scope scope)
    {
        var arguments = call.ArgumentList.Arguments;
        switch (name)
        {
            case "AddPolicy" when arguments.Count == 2:
                if (Text(arguments[0].Expression, scope) is { } policy)
                {
                    Policies.AddNamed(policy, AuthReader.Policy(arguments[1].Expression), _conditions.Count > 0 ? Doubt : null);
                }

                return true;
            case "SetFallbackPolicy" or "SetDefaultPolicy" when arguments.Count == 1:
                SetPolicy(name == "SetFallbackPolicy", arguments[0].Expression);
                return true;
            case "UseAuthorization":
                _usesAuthorization |= Doubt is null;
                return true;
            case "UseStartup":
                var type = (call.Expression.DescendantNodesAndSelf().OfType<GenericNameSyntax>().LastOrDefault(g => g.Identifier.ValueText == name)?.TypeArgumentList.Arguments[0])
                           ?? call.DescendantNodes().OfType<TypeOfExpressionSyntax>().FirstOrDefault()?.Type;
                if (type is null)
                {
                    Notices.Add("The Startup class couldn't be found from UseStartup().");
                }
                else
                {
                    _startups.Enqueue(SourceIndex.SimpleName(type));
                }

                return true;
            case "Add" or "AddService" when call.Expression is MemberAccessExpressionSyntax { Expression: var list } && SourceIndex.SimpleName(list) == "Filters":
                AddFilter(call, scope);
                return true;
            case "Add" when call.Expression is MemberAccessExpressionSyntax { Expression: var list } && SourceIndex.SimpleName(list) == "Conventions" && arguments.Count == 1:
                AddConvention(arguments[0].Expression);
                return true;
            case "AuthorizeFolder" or "AuthorizePage" or "AuthorizeAreaFolder" or "AuthorizeAreaPage"
                or "AllowAnonymousToFolder" or "AllowAnonymousToPage" or "AllowAnonymousToAreaFolder" or "AllowAnonymousToAreaPage" when arguments.Count > 0:
                AddPageRule(name, arguments, scope);
                return true;
            case "AddPageRoute" or "WithRazorPagesRoot" or "WithRazorPagesAtContentRoot":
                Notices.Add($"{name}() changes routes of Razor Pages: the ones listed may be different.");
                return true;
            case "UseMiddleware" or "UseWhen":
                var middleware = call.Expression.DescendantNodes().OfType<TypeArgumentListSyntax>().LastOrDefault()?.Arguments.FirstOrDefault();
                if (middleware is not null && AuthReader.FilterChecks(middleware, _index))
                {
                    Notices.Add($"{SourceIndex.SimpleName(middleware)} (middleware) may check users before the endpoints: what it does isn't counted here.");
                }

                return false;
            default:
                return false;
        }
    }

    private void AddMvc(AuthFact fact) => MvcFacts.Add(_unreached is not null
        ? new AuthFact(AuthFactKind.Unclear, $"{fact.Text}, but {_unreached}") : _conditions.Count > 0 ? fact.OnlyWhen(string.Join(" and ", _conditions)) : fact);

    private void AddFilter(InvocationExpressionSyntax call, Scope scope)
    {
        var argument = call.ArgumentList.Arguments.FirstOrDefault()?.Expression;
        var type = (call.Expression as MemberAccessExpressionSyntax)?.Name is GenericNameSyntax generic ? generic.TypeArgumentList.Arguments[0]
            : argument is TypeOfExpressionSyntax of ? of.Type : (argument as ObjectCreationExpressionSyntax)?.Type;
        var text = $"The filter {(type is null ? AuthReader.Flat(argument?.ToString() ?? "?") : SourceIndex.SimpleName(type))} for all controllers";
        switch (type is null ? null : SourceIndex.SimpleName(type))
        {
            case "AuthorizeFilter":
                var given = (argument as ObjectCreationExpressionSyntax)?.ArgumentList?.Arguments.FirstOrDefault()?.Expression;
                AddMvc(new AuthFact(AuthFactKind.Authorize, text, given switch
                {
                    null => null,
                    _ when Text(given, scope) is { } name => [new PolicyRef(name, null, given.ToString())],
                    _ => [new PolicyRef(null, AuthReader.Policy(given), AuthReader.Flat(given.ToString()))],
                }));
                break;
            case "AllowAnonymousFilter":
                AddMvc(new AuthFact(AuthFactKind.Anonymous, text));
                break;
            case null:
                AddMvc(new AuthFact(AuthFactKind.Unclear, $"{text} may check the user"));
                break;
            default:
                if (AuthReader.FilterChecks(type!, _index))
                {
                    AddMvc(new AuthFact(AuthFactKind.Unclear, $"{text} may check the user"));
                }

                break;
        }
    }

    private void AddConvention(ExpressionSyntax convention)
    {
        var type = (convention as ObjectCreationExpressionSyntax)?.Type;
        var own = type is null ? null : _index.Find(SourceIndex.SimpleName(type), type).Type;
        if (type is not null && SourceIndex.SimpleName(type).Contains("Transformer", StringComparison.Ordinal))
        {
            Notices.Add($"{SourceIndex.SimpleName(type)} rewrites routes: they are listed as written in the code.");
        }

        if (own is null ? type is null || AuthReader.LooksLikeCheck(SourceIndex.SimpleName(type)) : own.Declarations.Any(d => AuthReader.SetsRules(d.ToString())))
        {
            AddMvc(new AuthFact(AuthFactKind.Unclear, $"The convention {AuthReader.Flat(convention.ToString())} may change who can call it"));
        }
    }

    private void AddPageRule(string name, SeparatedSyntaxList<ArgumentSyntax> arguments, Scope scope)
    {
        var area = name.Contains("Area", StringComparison.Ordinal);
        var at = area ? 1 : 0;
        if (arguments.Count <= at)
        {
            return;
        }

        var path = Text(arguments[at].Expression, scope);
        var areaName = area ? Text(arguments[0].Expression, scope) : null;
        var text = $"{name}({string.Join(", ", arguments)})";
        var policy = arguments.Count > at + 1 ? AuthReader.Named(arguments[at + 1].Expression, _index, e => Text(e, scope)) : null;
        var fact = new AuthFact(name.StartsWith("Allow", StringComparison.Ordinal) ? AuthFactKind.Anonymous : AuthFactKind.Authorize, text, policy is null ? null : [policy]);
        if (_conditions.Count > 0)
        {
            fact = fact.OnlyWhen(string.Join(" and ", _conditions));
        }

        if (_unreached is not null || path is null || (area && areaName is null))
        {
            // It may be for any page.
            PageRules.Add(new PageRule(true, null, null, new AuthFact(AuthFactKind.Unclear, $"{text}: {_unreached ?? "its path can't be read from the code"}")));
            return;
        }

        PageRules.Add(new PageRule(name.Contains("Folder", StringComparison.Ordinal), areaName, path, fact));
    }

    // ------------------------------------------------------------ groups and endpoints

    /// <summary>Calls that say who may call a group or an endpoint, or that surely don't change it. True when the call was one.</summary>
    private bool Rule(RouteNode node, string name, InvocationExpressionSyntax call, Scope scope)
    {
        var arguments = call.ArgumentList.Arguments;
        switch (name)
        {
            case "RequireAuthorization":
                AddFact(node, RequireAuthorization(call, node, scope));
                return true;
            case "AllowAnonymous":
                AddFact(node, new AuthFact(AuthFactKind.Anonymous, "AllowAnonymous()" + On(node)));
                return true;
            case "ShortCircuit":
                AddFact(node, new AuthFact(AuthFactKind.SkipsFallback, "ShortCircuit()"));
                return true;
            case "WithMetadata":
                foreach (var argument in arguments)
                {
                    var made = (argument.Expression as ObjectCreationExpressionSyntax)?.Type;
                    var type = made is null ? null : SourceIndex.SimpleName(made);
                    if (type is "AuthorizeAttribute" or "AllowAnonymousAttribute" && Attribute(argument.Expression) is { } fact)
                    {
                        AddFact(node, fact with { Text = "WithMetadata" + fact.Text + On(node) });
                    }
                    else if (type is null || AuthReader.LooksLikeCheck(type))
                    {
                        AddFact(node, new AuthFact(AuthFactKind.Unclear, $"WithMetadata({AuthReader.Flat(argument.ToString())}) may change who can call it"));
                    }
                }

                return true;
            case "AddEndpointFilter" or "AddEndpointFilterFactory":
                var filter = call.Expression.DescendantNodes().OfType<TypeArgumentListSyntax>().LastOrDefault()?.Arguments.LastOrDefault()
                             ?? (arguments.FirstOrDefault()?.Expression as ObjectCreationExpressionSyntax)?.Type;
                var text = filter is null ? "An endpoint filter" : $"The endpoint filter {SourceIndex.SimpleName(filter)}";
                if (filter is null ? arguments.FirstOrDefault()?.Expression is not AnonymousFunctionExpressionSyntax || AuthReader.ChecksUser(arguments.ToString()) : AuthReader.FilterChecks(filter, _index))
                {
                    AddFact(node, new AuthFact(AuthFactKind.Unclear, $"{text}{On(node)} may check the user"));
                }
                else
                {
                    node.Notes.Add($"{text}{On(node)} runs before it.");
                }

                return true;
            case "AddAdditionalAssemblies":
                if (Mappings.FirstOrDefault(m => m.Node == node) is { } components)
                {
                    foreach (var argument in arguments)
                    {
                        components.MoreAssemblies.Add(argument.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Assembly", Expression: TypeOfExpressionSyntax of } ? of.Type : null);
                    }
                }

                return true;
            default:
                return s_neutral.Contains(name) && !node.IsApp;
        }
    }

    private AuthFact? Attribute(ExpressionSyntax created)
    {
        // "new AuthorizeAttribute("x") { Roles = "y" }" reads like the attribute it makes.
        var creation = (ObjectCreationExpressionSyntax)created;
        var inside = string.Join(", ", (creation.ArgumentList?.Arguments.Select(a => a.ToString()) ?? []).Concat(creation.Initializer?.Expressions.Select(e => e.ToString()) ?? []));
        var source = SyntaxFactory.ParseCompilationUnit($"[{creation.Type}({inside})] class X {{ }}");
        var attribute = source.DescendantNodes().OfType<AttributeSyntax>().FirstOrDefault();
        if (attribute is null)
        {
            return null;
        }

        var fact = AuthReader.Read(attribute, "it", _index);
        return fact is null ? null : fact with { Text = $"({AuthReader.Flat(creation.ToString())})" };
    }

    private static string On(RouteNode node) => node.IsEndpoint ? string.Empty : node.IsApp ? " on the app" : $" on the group {node.Route}";

    private AuthFact RequireAuthorization(InvocationExpressionSyntax call, RouteNode node, Scope scope)
    {
        var arguments = call.ArgumentList.Arguments;
        var text = $"RequireAuthorization({AuthReader.Flat(arguments.ToString())}){On(node)}";
        if (arguments.Count == 0)
        {
            return new AuthFact(AuthFactKind.Authorize, text);
        }

        var policies = new List<PolicyRef>();
        foreach (var argument in arguments.Select(a => a.Expression))
        {
            if (argument is ObjectCreationExpressionSyntax { Type: var type } && SourceIndex.SimpleName(type) == "AuthorizeAttribute" && Attribute(argument) is { } attribute)
            {
                if (attribute.HasRoles || attribute.Policies is null)
                {
                    return attribute with { Text = text };
                }

                policies.AddRange(attribute.Policies);
            }
            else if (argument is LambdaExpressionSyntax or InvocationExpressionSyntax or ObjectCreationExpressionSyntax && Text(argument, scope) is null)
            {
                policies.Add(new PolicyRef(null, AuthReader.Policy(argument), AuthReader.Flat(argument.ToString())));
            }
            else
            {
                policies.Add(AuthReader.Named(argument, _index, e => Text(e, scope)));
            }
        }

        return new AuthFact(AuthFactKind.Authorize, text, policies);
    }

    /// <summary>A Map call of ASP.NET Core: the group or endpoint it makes. Null when it isn't one.</summary>
    private RouteNode? Map(RouteNode node, string name, InvocationExpressionSyntax call, Scope scope)
    {
        if (node.IsEndpoint)
        {
            return null;
        }

        var arguments = call.ArgumentList.Arguments;
        string Pattern(int index) => arguments.Count <= index ? string.Empty
            : Text(arguments[index].Expression, scope) ?? $"<{AuthReader.Flat(arguments[index].Expression.ToString())}>";

        if (name == "MapGroup")
        {
            return new RouteNode(node, Pattern(0), _conditions);
        }

        if (s_verbs.TryGetValue(name, out var verb))
        {
            if (arguments.Count == 0)
            {
                return null;
            }

            var handler = arguments[^1].Expression;
            if (name == "Map" && IsBranch(handler, scope))
            {
                // app.Map("/path", branch => ...) is a branch of the pipeline, not an endpoint.
                var branch = Lost("requests take a branch of the pipeline", new RouteNode(node, Pattern(0), _conditions));
                if (Eval(handler, scope) is Lambda lambda)
                {
                    Walk(lambda, branch);
                }

                return node;
            }

            if (name == "MapMethods")
            {
                var verbs = arguments.Count > 1 ? arguments[1].Expression.DescendantNodesAndSelf().OfType<ExpressionSyntax>()
                    .Where(e => e is LiteralExpressionSyntax or MemberAccessExpressionSyntax)
                    .Select(e => Text(e, scope) ?? (e as MemberAccessExpressionSyntax)?.Name.Identifier.ValueText.ToUpperInvariant()).OfType<string>().ToList() : [];
                verb = verbs.Count > 0 ? string.Join(", ", verbs) : "?";
            }

            var isDefault = name == "MapFallback" && arguments.Count == 1;
            return Add(MapKind.Handler, node, isDefault ? "{*path:nonfile}" : Pattern(0), verb, name, call, handler, scope);
        }

        var type = call.Expression.DescendantNodesAndSelf().OfType<GenericNameSyntax>().FirstOrDefault(g => g.Identifier.ValueText == name)?.TypeArgumentList.Arguments[0];
        switch (name)
        {
            case "MapControllers":
                return Add(MapKind.Controllers, node, string.Empty, string.Empty, name, call);
            case "MapDefaultControllerRoute":
                return Add(MapKind.ControllerRoute, node, "{controller=Home}/{action=Index}/{id?}", string.Empty, name, call);
            case "MapControllerRoute" or "MapAreaControllerRoute":
                var area = name == "MapAreaControllerRoute" ? Argument("areaName", 1) : null;
                var pattern = Argument("pattern", area is null ? 1 : 2);
                var made = Add(MapKind.ControllerRoute, node, pattern ?? "<?>", string.Empty, name, call, area: area);
                return made;
            case "MapRazorPages":
                return Add(MapKind.RazorPages, node, string.Empty, string.Empty, name, call);
            case "MapRazorComponents":
                return Add(MapKind.RazorComponents, node, string.Empty, string.Empty, name, call, type: type);
            case "MapBlazorHub":
                return Add(MapKind.BlazorHub, node, string.Empty, string.Empty, name, call);
            case "MapFallbackToPage":
                return Add(MapKind.FallbackPage, node, Pattern(arguments.Count > 1 ? 1 : 0), string.Empty, name, call);
            case "MapHub":
                return Add(MapKind.Hub, node, Pattern(0), string.Empty, name, call, type: type);
            case "MapGrpcService":
                return Add(MapKind.Grpc, node, string.Empty, "POST", name, call, type: type);
            case "MapStaticAssets" or "MapShortCircuit":
                // Files meant to be public, and addresses that only answer 404.
                return new RouteNode(node, string.Empty, _conditions) { IsEndpoint = true };
            case "MapHealthChecks":
                return Add(MapKind.Other, node, Pattern(0), "ANY", name, call);
            case "MapOpenApi":
                return Add(MapKind.Other, node, arguments.Count > 0 ? Pattern(0) : "/openapi/{documentName}.json", "GET", name, call);
            case "MapFallbackToFile":
                return Add(MapKind.Other, node, arguments.Count > 1 ? Pattern(0) : "{*path:nonfile}", "GET", name, call);
            case "MapIdentityApi":
                var identity = Add(MapKind.Other, node, "(register, login, refresh, manage...)", string.Empty, name, call);
                identity.Facts.Add(new AuthFact(AuthFactKind.Unclear, "ASP.NET Core Identity adds these: /manage needs a login; /register, /login and the others are open"));
                return identity;
            case "MapReverseProxy":
                var proxy = Add(MapKind.Other, node, "(the routes of the proxy)", "ANY", name, call);
                proxy.Facts.Add(new AuthFact(AuthFactKind.Unclear, "Each route can have an AuthorizationPolicy in its configuration, which isn't read"));
                return proxy;
            default:
                return null;
        }

        string? Argument(string named, int position)
        {
            var argument = arguments.FirstOrDefault(a => a.NameColon?.Name.Identifier.ValueText == named) ?? (arguments.Count > position && arguments[position].NameColon is null ? arguments[position] : null);
            return argument is null ? null : Text(argument.Expression, scope) ?? $"<{AuthReader.Flat(argument.Expression.ToString())}>";
        }
    }

    private RouteNode AddOther(RouteNode node, string name, InvocationExpressionSyntax call, Scope scope)
    {
        var route = call.ArgumentList.Arguments.Select(a => Text(a.Expression, scope)).FirstOrDefault(t => t is not null);
        var made = Add(MapKind.Other, node, route ?? $"({name})", string.Empty, name, call);
        made.Facts.Add(new AuthFact(AuthFactKind.Unclear, $"{name}() comes from a package and may set its own rules"));
        return made;
    }

    private RouteNode Add(MapKind kind, RouteNode parent, string pattern, string method, string name, InvocationExpressionSyntax call,
        ExpressionSyntax? handler = null, Scope? scope = null, TypeSyntax? type = null, string? area = null)
    {
        var node = new RouteNode(parent, pattern, _conditions) { IsEndpoint = true };
        MethodDeclarationSyntax? handlerMethod = null;
        LocalFunctionStatementSyntax? function = null;
        if (handler is IdentifierNameSyntax or MemberAccessExpressionSyntax && scope is not null)
        {
            (handlerMethod, function) = HandlerOf(handler, scope);
        }

        Mappings.Add(new Mapping(kind, node, method, name, call) { Handler = handler, HandlerMethod = handlerMethod, HandlerFunction = function, Type = type, Area = area });
        return node;
    }

    private (MethodDeclarationSyntax? Method, LocalFunctionStatementSyntax? Function) HandlerOf(ExpressionSyntax handler, Scope scope)
    {
        var name = SourceIndex.SimpleName(handler);
        if (handler is MemberAccessExpressionSyntax { Expression: var target } && target is not ThisExpressionSyntax)
        {
            var found = _index.Find(SourceIndex.SimpleName(target), target).Type;
            var methods = found?.Methods.Where(m => m.Identifier.ValueText == name).ToList();
            return (methods is { Count: 1 } ? methods[0] : null, null);
        }

        if (scope.Function(name) is { } local)
        {
            return (null, local.Function);
        }

        var owner = handler.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
        var own = owner is null ? [] : _index.All(owner.Identifier.ValueText).Where(t => t.Declarations.Contains(owner))
            .SelectMany(t => _index.Bases(t, out _, out _)).SelectMany(t => t.Methods).Where(m => m.Identifier.ValueText == name).ToList();
        return (own.Count == 1 ? own[0] : null, null);
    }

    /// <summary>The lambda or method takes an IApplicationBuilder: it uses its only parameter to add middleware.</summary>
    private bool IsBranch(ExpressionSyntax handler, Scope scope)
    {
        if (handler is IdentifierNameSyntax or MemberAccessExpressionSyntax)
        {
            var (method, function) = HandlerOf(handler, scope);
            return (method?.ParameterList ?? function?.ParameterList)?.Parameters is [var only] && SourceIndex.SimpleName(only.Type) == "IApplicationBuilder";
        }

        return handler is AnonymousFunctionExpressionSyntax lambda && Parameters(lambda) is [var parameter]
               && (parameter.Type is null
                   ? lambda.Body.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>().Any(m => m.Expression is IdentifierNameSyntax id
                       && id.Identifier.ValueText == parameter.Identifier.ValueText && (m.Name.Identifier.ValueText is "Run" || m.Name.Identifier.ValueText.StartsWith("Use", StringComparison.Ordinal)))
                   : SourceIndex.SimpleName(parameter.Type) == "IApplicationBuilder");
    }
}
