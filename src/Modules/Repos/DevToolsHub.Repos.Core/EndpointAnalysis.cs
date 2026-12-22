using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DevToolsHub.Repos.Core;

/// <summary>The endpoints of one app: what its start maps, put together with its controllers and pages.</summary>
internal sealed partial class EndpointAnalysis
{
    private readonly EndpointProject _host;
    private readonly IReadOnlyList<EndpointProject> _projects;
    private readonly SourceIndex _index;
    private readonly EndpointStartup _startup;
    private readonly CancellationToken _cancellationToken;
    private readonly List<EndpointInfo> _endpoints = [];
    private readonly List<string> _notices = [];

    public EndpointAnalysis(EndpointProject host, IReadOnlyList<EndpointProject> projects, CancellationToken cancellationToken)
    {
        _host = host;
        _projects = projects;
        _cancellationToken = cancellationToken;
        _index = new SourceIndex(projects);
        _startup = new EndpointStartup(host, projects, _index, cancellationToken);
    }

    public EndpointApp Run()
    {
        _startup.Run();
        foreach (var mapping in _startup.Mappings)
        {
            AddMapping(mapping);
        }

        AddControllers();
        AddRazorPages();
        AddBlazorPages();

        if (!_host.HasEntryPoint)
        {
            _notices.Add($"{_host.Name} has no Program.cs with the start of an app, and no app of this folder uses it: what an app adds around it isn't known.");
        }

        _notices.AddRange(_startup.Notices);
        foreach (var (package, name) in new[] { ("FastEndpoints", "FastEndpoints"), ("Carter", "Carter"), ("Microsoft.AspNetCore.OData", "OData"), ("Wolverine.Http", "Wolverine"), ("WolverineFx.Http", "Wolverine") })
        {
            if (_projects.Any(p => p.HasPackage(package)))
            {
                _notices.Add($"It uses {name}, which adds endpoints in its own way: some may be missing or incomplete.");
            }
        }

        if (_projects.Any(p => p.HasPackage("Microsoft.AspNetCore.Identity.UI")))
        {
            _notices.Add("It uses the pages of ASP.NET Core Identity (/Identity/Account/...), which come from a package: they aren't listed.");
        }

        _notices.AddRange(_projects.SelectMany(p => p.Notices));
        foreach (var file in _projects.SelectMany(p => p.Files))
        {
            if (file.Error is { } error)
            {
                _notices.Add($"{file.Name} couldn't be read well ({error}): endpoints may be missing.");
            }
            else if (file.IsParsed && ConditionalPattern.IsMatch(file.Text))
            {
                _notices.Add($"{file.Name} has #if code: it is read as in a Release build.");
            }
        }

        // The same call can be reached by more than one path with the same result.
        var endpoints = _endpoints.DistinctBy(e => (e.Kind, e.Method, e.Route, e.Handler, e.Access, e.File, e.Line, string.Join('\n', e.Reasons)))
            .OrderBy(e => e.Route, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Method, StringComparer.Ordinal).ToList();
        return new EndpointApp(_host.Name, _host.Path, endpoints, [.. _notices.Distinct()]);
    }

    [GeneratedRegex(@"^\s*#\s*(?:el)?if\b", RegexOptions.Multiline)]
    private static partial Regex ConditionalPattern { get; }

    // ------------------------------------------------------------ what the start maps by itself

    private void AddMapping(Mapping mapping)
    {
        var facts = mapping.Node.AllFacts.ToList();
        var notes = Notes(mapping.Node);
        switch (mapping.Kind)
        {
            case MapKind.Handler:
                AddHandler(mapping, facts, notes);
                break;
            case MapKind.Hub:
                AddClass(mapping, facts, notes, EndpointKind.SignalR);
                break;
            case MapKind.Grpc:
                AddGrpc(mapping, facts, notes);
                break;
            case MapKind.Other:
                Add(EndpointKind.Other, mapping.Method, mapping.Node.Route, mapping.Name + "()", facts, notes, mapping.Call);
                break;
        }
    }

    private void AddHandler(Mapping mapping, List<AuthFact> facts, List<string> notes)
    {
        var handler = "lambda";
        SyntaxNode? code = mapping.Handler;
        switch (mapping.Handler)
        {
            case LambdaExpressionSyntax lambda:
                facts.AddRange(Read(lambda.AttributeLists, "the lambda"));
                break;
            case IdentifierNameSyntax or MemberAccessExpressionSyntax:
                handler = AuthReader.Flat(mapping.Handler.ToString());
                code = (SyntaxNode?)mapping.HandlerMethod ?? mapping.HandlerFunction;
                if (code is null)
                {
                    facts.Add(new AuthFact(AuthFactKind.Unclear, $"The code of {handler} wasn't found, and it may have its own attributes"));
                }
                else
                {
                    facts.AddRange(Read(mapping.HandlerMethod?.AttributeLists ?? mapping.HandlerFunction!.AttributeLists, handler));
                }

                break;
            case not AnonymousFunctionExpressionSyntax:
                handler = AuthReader.Flat(mapping.Handler?.ToString() ?? mapping.Name);
                facts.Add(new AuthFact(AuthFactKind.Unclear, $"The handler {handler} couldn't be followed, and it may have its own attributes"));
                break;
        }

        AddCheckNote(code, notes);
        Add(EndpointKind.MinimalApi, mapping.Method, mapping.Node.Route, handler, facts, notes, mapping.Call);
    }

    private void AddClass(Mapping mapping, List<AuthFact> facts, List<string> notes, EndpointKind kind)
    {
        var name = mapping.Type is null ? mapping.Name + "()" : SourceIndex.SimpleName(mapping.Type);
        var type = AddTypeFacts(mapping.Type, facts, ["Hub"]);
        if (type?.Methods.Any(m => m.AttributeLists.Count > 0 && Read(m.AttributeLists, m.Identifier.ValueText).Any(f => f.Kind == AuthFactKind.Authorize)) == true)
        {
            notes.Add("Some of its methods have their own [Authorize].");
        }

        Add(kind, mapping.Method, mapping.Node.Route, name, facts, notes, mapping.Call);
    }

    private void AddGrpc(Mapping mapping, List<AuthFact> facts, List<string> notes)
    {
        var type = AddTypeFacts(mapping.Type, facts, null);
        var name = mapping.Type is null ? "?" : SourceIndex.SimpleName(mapping.Type);
        var methods = type?.Methods.Where(m => m.Modifiers.Any(SyntaxKind.OverrideKeyword) && m.Modifiers.Any(SyntaxKind.PublicKeyword)).ToList() ?? [];
        foreach (var method in methods)
        {
            Add(EndpointKind.Grpc, "POST", $"(gRPC) {name}/{method.Identifier.ValueText}", $"{name}.{method.Identifier.ValueText}",
                [.. facts, .. Read(method.AttributeLists, method.Identifier.ValueText)], notes, method);
        }

        if (methods.Count == 0)
        {
            Add(EndpointKind.Grpc, "POST", $"(gRPC) {name}", name, facts, notes, mapping.Call);
        }
    }

    /// <summary>The attributes of a type and of what it derives from; what can't be found is said.</summary>
    /// <param name="known">Bases of ASP.NET Core with no rules; null when any other base is expected (a generated one).</param>
    private SourceType? AddTypeFacts(TypeSyntax? name, List<AuthFact> facts, string[]? known)
    {
        var lookup = name is null ? default : _index.Find(SourceIndex.SimpleName(name), name);
        if (lookup.Type is not { } type)
        {
            facts.Add(new AuthFact(AuthFactKind.Unclear, $"The class {name?.ToString() ?? "it uses"} wasn't found, and it may have its own attributes"));
            return null;
        }

        facts.AddRange(TypeFacts(type, known));
        return type;
    }

    private List<AuthFact> TypeFacts(SourceType type, string[]? known)
    {
        var facts = new List<AuthFact>();
        var bases = _index.Bases(type, out var ambiguous, out var outside);
        foreach (var one in bases.Where(b => b.Declarations[0] is not InterfaceDeclarationSyntax))
        {
            facts.AddRange(Read(one.Attributes, one.Name));
        }

        if (ambiguous)
        {
            facts.Add(new AuthFact(AuthFactKind.Unclear, $"A base class of {type.Name} has the name of more than one type, and may have its own attributes"));
        }

        // Interfaces give no attributes to the class; by convention their names begin with I.
        var other = known is null ? null : outside.FirstOrDefault(o => !known.Contains(o, StringComparer.Ordinal) && !InterfacePattern.IsMatch(o));
        if (other is not null)
        {
            facts.Add(new AuthFact(AuthFactKind.Unclear, $"{type.Name} derives from {other}, which isn't in this code and may have its own attributes"));
        }

        return facts;
    }

    [GeneratedRegex("^I[A-Z]")]
    private static partial Regex InterfacePattern { get; }

    private IEnumerable<AuthFact> Read(SyntaxList<AttributeListSyntax> lists, string where) => Read(lists.SelectMany(l => l.Attributes), where);

    private IEnumerable<AuthFact> Read(IEnumerable<AttributeSyntax> attributes, string where) =>
        attributes.Select(a => AuthReader.Read(a, where, _index)).OfType<AuthFact>();

    private static List<string> Notes(RouteNode node)
    {
        var notes = node.Chain.SelectMany(n => n.Notes).Distinct().ToList();
        var conditions = node.Chain.SelectMany(n => n.Conditions).Distinct().ToList();
        if (conditions.Count > 0)
        {
            notes.Insert(0, "Only mapped when " + string.Join(" and ", conditions) + ".");
        }

        return notes;
    }

    private static void AddCheckNote(SyntaxNode? code, List<string> notes)
    {
        if (code is not null && AuthReader.ChecksUser(code.ToString()))
        {
            notes.Add("Its own code seems to check the user: that isn't counted.");
        }
    }

    private void Add(EndpointKind kind, string method, string route, string handler, IReadOnlyCollection<AuthFact> facts, IEnumerable<string> notes, SyntaxNode at)
    {
        var decision = _startup.Policies.Decide(facts);
        Add(kind, method, route, handler, decision, notes, at);
    }

    private void Add(EndpointKind kind, string method, string route, string handler, (EndpointAccess Access, List<string> Reasons, List<string> Notes) decision, IEnumerable<string> notes, SyntaxNode at) =>
        Add(kind, method, route, handler, decision, notes, at.SyntaxTree.FilePath, Line(at));

    private void Add(EndpointKind kind, string method, string route, string handler, (EndpointAccess Access, List<string> Reasons, List<string> Notes) decision, IEnumerable<string> notes, string file, int line) =>
        _endpoints.Add(new EndpointInfo(kind, method, route, handler, decision.Access, decision.Reasons, [.. decision.Notes.Concat(notes).Distinct()], file, line));

    private static int Line(SyntaxNode node)
    {
        // The name in a chained call or a declaration, not the attributes above it.
        var token = node switch
        {
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member } => member.Name.Identifier,
            MethodDeclarationSyntax method => method.Identifier,
            TypeDeclarationSyntax type => type.Identifier,
            _ => node.GetFirstToken(),
        };
        return token.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
    }

    // ------------------------------------------------------------ controllers

    private void AddControllers()
    {
        var maps = _startup.Mappings.Where(m => m.Kind is MapKind.Controllers or MapKind.ControllerRoute).ToList();
        foreach (var name in _index.TypeNames.Order(StringComparer.Ordinal).ToList())
        {
            _cancellationToken.ThrowIfCancellationRequested();
            foreach (var type in ControllerCandidates(name))
            {
                AddController(type, maps);
            }
        }
    }

    private IEnumerable<SourceType> ControllerCandidates(string name) => _index.All(name).Where(t => IsController(t, _index));

    /// <summary>What ASP.NET Core takes for a controller: its name ends in Controller, or it (or a base) has [Controller] or [ApiController].</summary>
    internal static bool IsController(SourceType type, SourceIndex index) =>
        type.Declarations[0] is ClassDeclarationSyntax { Parent: not TypeDeclarationSyntax } or RecordDeclarationSyntax { Parent: not TypeDeclarationSyntax }
        && type.Has(SyntaxKind.PublicKeyword) && !type.Has(SyntaxKind.AbstractKeyword) && !type.Has(SyntaxKind.StaticKeyword) && type.Declarations[0].TypeParameterList is null
        && index.Bases(type, out _, out _) is var bases
        && !bases.SelectMany(b => b.Attributes).Any(a => AuthReader.Name(a) == "NonController")
        && (type.Name.EndsWith("Controller", StringComparison.OrdinalIgnoreCase) || bases.SelectMany(b => b.Attributes).Any(a => AuthReader.Name(a) is "ApiController" or "Controller"));

    private void AddController(SourceType type, List<Mapping> maps)
    {
        var bases = _index.Bases(type, out _, out _).Where(b => b.Declarations[0] is not InterfaceDeclarationSyntax).ToList();
        var typeFacts = TypeFacts(type, ["ControllerBase", "Controller", "ODataController", "object"]);
        var routes = bases.Select(b => Attributes(b.Attributes, "Route").ToList()).FirstOrDefault(r => r.Count > 0) ?? [];
        var area = bases.SelectMany(b => Attributes(b.Attributes, "Area")).Select(a => Argument(a)).FirstOrDefault();
        var name = type.Name.EndsWith("Controller", StringComparison.OrdinalIgnoreCase) ? type.Name[..^10] : type.Name;
        var overridden = new HashSet<string>(StringComparer.Ordinal);
        foreach (var declaring in bases)
        {
            foreach (var method in declaring.Methods)
            {
                var signature = method.Identifier.ValueText + "(" + string.Join(',', method.ParameterList.Parameters.Select(p => p.Type?.ToString())) + ")";
                if (!method.Modifiers.Any(SyntaxKind.PublicKeyword) || method.Modifiers.Any(SyntaxKind.StaticKeyword) || method.Modifiers.Any(SyntaxKind.AbstractKeyword)
                    || method.TypeParameterList is not null || signature is "Dispose()" or "ToString()" or "GetHashCode()" || !overridden.Add(signature))
                {
                    continue;
                }

                // An override also has the attributes of the methods it overrides.
                var family = bases.SelectMany(b => b.Methods).Where(m => m == method
                    || (method.Modifiers.Any(SyntaxKind.OverrideKeyword) && m.Identifier.ValueText == method.Identifier.ValueText
                        && m.ParameterList.Parameters.Count == method.ParameterList.Parameters.Count)).ToList();
                var attributes = family.SelectMany(m => m.AttributeLists).SelectMany(l => l.Attributes).ToList();
                if (attributes.Exists(a => AuthReader.Name(a) == "NonAction"))
                {
                    continue;
                }

                var action = Attributes(attributes, "ActionName").Select(a => Argument(a)).FirstOrDefault()
                             ?? (method.Identifier.ValueText is { Length: > 5 } text && text.EndsWith("Async", StringComparison.Ordinal) ? text[..^5] : method.Identifier.ValueText);
                List<AuthFact> facts = [.. typeFacts, .. Read(attributes, $"{type.Name}.{method.Identifier.ValueText}"), .. _startup.MvcFacts];
                AddAction(new Action(type, method, name, action, area, routes, attributes, facts), maps);
            }
        }
    }

    private sealed record Action(SourceType Type, MethodDeclarationSyntax Method, string Controller, string Name, string? Area,
        List<AttributeSyntax> Routes, List<AttributeSyntax> Attributes, List<AuthFact> Facts)
    {
        public string Handler => $"{Type.Name}.{Method.Identifier.ValueText}";
    }

    private void AddAction(Action action, List<Mapping> maps)
    {
        var templates = new List<(string Verb, string? Template)>();
        var plainVerbs = new List<string>();
        foreach (var attribute in action.Attributes)
        {
            var verb = AuthReader.Name(attribute) switch
            {
                "HttpGet" => "GET", "HttpPost" => "POST", "HttpPut" => "PUT", "HttpDelete" => "DELETE", "HttpPatch" => "PATCH", "HttpHead" => "HEAD", "HttpOptions" => "OPTIONS",
                "AcceptVerbs" => string.Join(", ", attribute.ArgumentList?.Arguments.Where(a => a.NameEquals is null).Select(a => _index.Text(a.Expression)?.ToUpperInvariant() ?? "?") ?? []),
                _ => null,
            };
            if (verb is null)
            {
                continue;
            }

            var template = verb.Contains(',', StringComparison.Ordinal) || AuthReader.Name(attribute) == "AcceptVerbs"
                ? attribute.ArgumentList?.Arguments.FirstOrDefault(a => a.NameEquals?.Name.Identifier.ValueText == "Route") is { } named ? _index.Text(named.Expression) : null
                : Argument(attribute);
            if (template is null)
            {
                plainVerbs.Add(verb);
            }
            else
            {
                templates.Add((verb, template));
            }
        }

        var verbs = plainVerbs.Count > 0 ? string.Join(", ", plainVerbs.Distinct()) : "ANY";
        var ownRoutes = Attributes(action.Attributes, "Route").ToList();
        templates.AddRange(ownRoutes.Select(r => (verbs, Argument(r))));
        if (ownRoutes.Count == 0 && plainVerbs.Count > 0 && (templates.Count == 0 || action.Routes.Count > 0))
        {
            templates.Add((verbs, null));
        }

        if (templates.Count == 0)
        {
            templates.Add((verbs, null));
        }

        var notes = new List<string>();
        AddCheckNote(action.Method, notes);
        var byRoute = action.Routes.Count > 0 || templates.Exists(t => t.Template is not null);
        if (byRoute)
        {
            var prefixes = action.Routes.Count > 0 ? action.Routes.Select(r => Argument(r) ?? string.Empty).ToList() : [string.Empty];
            foreach (var (verb, template) in templates)
            {
                var isRooted = template is not null && (template.StartsWith('/') || template.StartsWith("~/", StringComparison.Ordinal));
                foreach (var prefix in isRooted ? [string.Empty] : prefixes)
                {
                    AddMapped(action, verb, Tokens(RouteNode.Join([prefix, template?.TrimStart('~') ?? string.Empty]), action), maps, notes);
                }
            }

            return;
        }

        // No route of its own: the patterns of MapControllerRoute lead to it.
        var found = false;
        foreach (var map in maps.Where(m => m.Kind == MapKind.ControllerRoute))
        {
            if (Conventional(map, action) is { } route)
            {
                found = true;
                Add(EndpointKind.Controller, verbs, route, action.Handler, [.. action.Facts, .. map.Node.AllFacts], [.. notes, .. Notes(map.Node)], action.Method);
            }
        }

        if (!found)
        {
            var decision = _startup.Policies.Decide([.. action.Facts, new AuthFact(AuthFactKind.Unclear, "No route to it was found: it may not be reachable")]);
            Add(EndpointKind.Controller, verbs, $"({action.Controller}/{action.Name})", action.Handler, decision, notes, action.Method);
        }
    }

    /// <summary>An action with its own route: every MapControllers() adds it, each with its group and rules.</summary>
    private void AddMapped(Action action, string verb, string route, List<Mapping> maps, List<string> notes)
    {
        // MapControllers and MapControllerRoute on the same group share the controllers: what the first is asked covers them.
        // One inside an if is apart: what it is asked doesn't reach the others.
        var groups = maps.GroupBy(m => m.Node.Parent).ToList();
        foreach (var group in groups)
        {
            var controllers = group.Where(m => m.Kind == MapKind.Controllers).Select(m => m.Node).ToList();
            foreach (var same in controllers.Count > 0 ? controllers.GroupBy(n => string.Join('\n', n.Conditions)).ToList() : [])
            {
                AddAt(same.First(), same.SelectMany(c => c.AllFacts).Distinct());
            }

            if (controllers.Count == 0)
            {
                foreach (var same in group.Select(m => m.Node).DistinctBy(n => string.Join('\n', n.Conditions)))
                {
                    AddAt(new RouteNode(group.Key, string.Empty, same.Conditions), group.Key!.AllFacts);
                }
            }
        }

        void AddAt(RouteNode node, IEnumerable<AuthFact> facts) =>
            Add(EndpointKind.Controller, verb, RouteNode.Join([node.Route, route]), action.Handler, [.. action.Facts, .. facts], [.. notes, .. Notes(node)], action.Method);

        if (groups.Count == 0)
        {
            Add(EndpointKind.Controller, verb, route, action.Handler,
                [.. action.Facts, new AuthFact(AuthFactKind.Unclear, "No MapControllers() was found: how controllers are added isn't known")], notes, action.Method);
        }
    }

    private static string? Conventional(Mapping map, Action action)
    {
        var pattern = map.Node.Route;
        var defaults = map.Call.ArgumentList.Arguments.Select(a => a.Expression).OfType<AnonymousObjectCreationExpressionSyntax>().FirstOrDefault()?.Initializers
            .Where(i => i.NameEquals is not null && i.Expression is LiteralExpressionSyntax)
            .ToDictionary(i => i.NameEquals!.Name.Identifier.ValueText, i => ((LiteralExpressionSyntax)i.Expression).Token.ValueText, StringComparer.OrdinalIgnoreCase) ?? [];

        bool Fill(string key, string? value)
        {
            var token = Regex.Match(pattern, @"\{" + key + @"(?:[=:?][^}]*)?\}", RegexOptions.IgnoreCase);
            if (token.Success)
            {
                if (value is null)
                {
                    return false;
                }

                pattern = pattern.Replace(token.Value, value, StringComparison.Ordinal);
                return true;
            }

            return string.Equals(key == "area" ? map.Area ?? defaults.GetValueOrDefault(key) : defaults.GetValueOrDefault(key), value, StringComparison.OrdinalIgnoreCase);
        }

        // A pattern that can't be read may lead to anything.
        if (pattern.Contains('<', StringComparison.Ordinal))
        {
            return $"{pattern} ({action.Controller}/{action.Name})";
        }

        return Fill("area", action.Area) && Fill("controller", action.Controller) && Fill("action", action.Name) ? pattern : null;
    }

    private static string Tokens(string route, Action action) => route
        .Replace("[controller]", action.Controller, StringComparison.OrdinalIgnoreCase)
        .Replace("[action]", action.Name, StringComparison.OrdinalIgnoreCase)
        .Replace("[area]", action.Area ?? "[area]", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<AttributeSyntax> Attributes(IEnumerable<AttributeSyntax> attributes, string name) => attributes.Where(a => AuthReader.Name(a) == name);

    /// <summary>The first argument without a name, or how it is written when it can't be read. Null without one.</summary>
    private string? Argument(AttributeSyntax attribute)
    {
        var argument = attribute.ArgumentList?.Arguments.FirstOrDefault(a => a.NameEquals is null);
        return argument is null ? null : _index.Text(argument.Expression) ?? $"<{AuthReader.Flat(argument.Expression.ToString())}>";
    }
}
