using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DevToolsHub.Repos.Core;

/// <summary>The directives of a .razor or .cshtml file.</summary>
internal sealed partial class RazorSource
{
    [GeneratedRegex(@"@\*.*?\*@|<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex CommentPattern { get; }

    [GeneratedRegex(@"^[ \t\uFEFF]*@page\b[ \t]*(?:""(?<route>[^""\r\n]*)"")?", RegexOptions.Multiline)]
    private static partial Regex PagePattern { get; }

    [GeneratedRegex(@"^[ \t\uFEFF]*@(?<name>inherits|model|using)[ \t]+(?<value>[^\r\n;]+)", RegexOptions.Multiline)]
    private static partial Regex DirectivePattern { get; }

    [GeneratedRegex(@"^[ \t\uFEFF]*@attribute[ \t]*\[", RegexOptions.Multiline)]
    private static partial Regex AttributePattern { get; }

    public RazorSource(SourceFile file)
    {
        File = file;
        // Comments go, but not their lines: the line numbers stay right.
        Text = CommentPattern.Replace(file.Text, m => new string('\n', m.Value.Count(c => c == '\n')));
        foreach (Match page in PagePattern.Matches(Text))
        {
            Line ??= Text.AsSpan(0, page.Index + (page.Length - page.Value.TrimStart().Length)).Count('\n') + 1;
            IsPage = true;
            if (page.Groups["route"].Success)
            {
                Routes.Add(page.Groups["route"].Value);
            }
        }

        foreach (Match directive in DirectivePattern.Matches(Text))
        {
            var value = directive.Groups["value"].Value.Trim();
            switch (directive.Groups["name"].Value)
            {
                case "using":
                    Usings.Add(value);
                    break;
                case "inherits":
                    Inherits = SyntaxFactory.ParseTypeName(value);
                    break;
                default:
                    Model = SyntaxFactory.ParseTypeName(value);
                    break;
            }
        }

        foreach (Match attribute in AttributePattern.Matches(Text))
        {
            var list = AttributeAt(attribute.Index + attribute.Length - 1);
            if (list is null)
            {
                HasUnreadAttribute = true;
            }
            else
            {
                Attributes.AddRange(list.Attributes);
            }
        }
    }

    /// <summary>The attribute whose bracket opens at <paramref name="start"/>; what comes after it is markup, not C#.</summary>
    private AttributeListSyntax? AttributeAt(int start)
    {
        var open = 0;
        foreach (var token in SyntaxFactory.ParseTokens(Text, start))
        {
            open += token.Kind() switch { SyntaxKind.OpenBracketToken => 1, SyntaxKind.CloseBracketToken => -1, _ => 0 };
            if (open == 0)
            {
                // Read alone: the positions of the tokens count from the start of the text given.
                var unit = SyntaxFactory.ParseCompilationUnit(Text[start..(start + token.Span.End)] + " class X { }");
                return unit.ContainsDiagnostics ? null : unit.DescendantNodes().OfType<AttributeListSyntax>().FirstOrDefault();
            }
        }

        return null;
    }

    public SourceFile File { get; }

    public string Text { get; }

    public bool IsPage { get; }

    public int? Line { get; }

    public List<string> Routes { get; } = [];

    public List<string> Usings { get; } = [];

    public List<AttributeSyntax> Attributes { get; } = [];

    public bool HasUnreadAttribute { get; }

    public TypeSyntax? Inherits { get; }

    public TypeSyntax? Model { get; }
}

internal sealed partial class EndpointAnalysis
{
    private readonly Dictionary<string, RazorSource> _razor = new(StringComparer.OrdinalIgnoreCase);

    private RazorSource Razor(SourceFile file)
    {
        if (!_razor.TryGetValue(file.Path, out var source))
        {
            _razor[file.Path] = source = new RazorSource(file);
        }

        return source;
    }

    private static bool IsUnder(string folder, string parent) =>
        string.Equals(folder, parent, StringComparison.OrdinalIgnoreCase) || folder.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>The attributes a page has in its own file, in the _Imports.razor or _ViewImports.cshtml above it, and in its code.</summary>
    private List<AuthFact> PageFacts(RazorSource page, TypeSyntax? baseType, string[] known)
    {
        var name = page.File.Name;
        var facts = Read(page.Attributes, name).ToList();
        if (page.HasUnreadAttribute)
        {
            facts.Add(new AuthFact(AuthFactKind.Unclear, $"An @attribute of {name} couldn't be read"));
        }

        var usings = page.Usings.ToList();
        var isComponent = page.File.Path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase);
        var shared = isComponent ? "_Imports.razor" : "_ViewImports.cshtml";
        var folder = Path.GetDirectoryName(page.File.Path)!;
        foreach (var imports in page.File.Project.Files.Where(f => f.Name.Equals(shared, StringComparison.OrdinalIgnoreCase) && IsUnder(folder, Path.GetDirectoryName(f.Path)!)).Select(Razor))
        {
            usings.AddRange(imports.Usings);
            facts.AddRange(Read(imports.Attributes, shared));
            if (imports.HasUnreadAttribute)
            {
                facts.Add(new AuthFact(AuthFactKind.Unclear, $"An @attribute of {shared} couldn't be read"));
            }

            baseType ??= imports.Inherits;
        }

        if (isComponent)
        {
            // Its class can go on in a .razor.cs, or in any other file.
            var parts = _index.All(Path.GetFileNameWithoutExtension(name)).Where(t => t.Project == page.File.Project && t.Has(SyntaxKind.PartialKeyword)).ToList();
            var beside = parts.Where(t => t.Declarations.Any(d => string.Equals(d.SyntaxTree.FilePath, page.File.Path + ".cs", StringComparison.OrdinalIgnoreCase))).ToList();
            parts = beside.Count > 0 ? beside : parts;
            if (parts.Count > 1)
            {
                facts.Add(new AuthFact(AuthFactKind.Unclear, $"More than one class is called {Path.GetFileNameWithoutExtension(name)}, and one of them may be the code of this page"));
            }
            else if (parts.Count == 1)
            {
                facts.AddRange(TypeFacts(parts[0], known));
            }
        }

        if (baseType is not null && !known.Contains(SourceIndex.SimpleName(baseType), StringComparer.Ordinal))
        {
            var lookup = _index.Find(SourceIndex.SimpleName(baseType), null, usings);
            if (lookup.Type is { } type)
            {
                facts.AddRange(TypeFacts(type, known));
            }
            else
            {
                facts.Add(new AuthFact(AuthFactKind.Unclear, $"The class {baseType} wasn't found, and it may have its own attributes"));
            }
        }

        return facts;
    }

    // ------------------------------------------------------------ Razor Pages

    private void AddRazorPages()
    {
        var maps = _startup.Mappings.Where(m => m.Kind == MapKind.RazorPages).ToList();
        foreach (var page in _projects.SelectMany(p => p.Files).Where(f => f.Path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase)).Select(Razor).Where(p => p.IsPage))
        {
            var parts = Path.GetRelativePath(page.File.Project.Folder, page.File.Path).Split(Path.DirectorySeparatorChar);
            var area = parts is ["Areas", var areaName, "Pages", ..] ? areaName : null;
            if (area is null && parts[0] != "Pages")
            {
                continue;
            }

            var path = "/" + Path.ChangeExtension(string.Join('/', parts.Skip(area is null ? 1 : 3)), null);
            var facts = PageFacts(page, page.Model ?? page.Inherits, ["PageModel", "Page"]);
            facts.AddRange(_startup.MvcFacts);
            facts.AddRange(_startup.PageRules.Where(r => Covers(r, area, path)).Select(r => r.Fact));
            var notes = new List<string>();
            var code = page.Model is null ? null : _index.Find(SourceIndex.SimpleName(page.Model), null, page.Usings).Type;
            if (code?.Methods.Any(m => m.Identifier.ValueText.StartsWith("On", StringComparison.Ordinal) && m.AttributeLists.SelectMany(l => l.Attributes).Any(a => AuthReader.Name(a) is "Authorize" or "AllowAnonymous")) == true)
            {
                notes.Add("[Authorize] and [AllowAnonymous] on a handler (OnGet, OnPost) have no effect: they only work on the page.");
            }

            var own = page.Routes.FirstOrDefault();
            var routes = new List<string>();
            if (own is not null && (own.StartsWith('/') || own.StartsWith("~/", StringComparison.Ordinal)))
            {
                routes.Add(own.TrimStart('~'));
            }
            else
            {
                var start = area is null ? path : $"/{area}{path}";
                routes.Add(RouteNode.Join([start.EndsWith("/Index", StringComparison.OrdinalIgnoreCase) ? start[..^6] : start, own ?? string.Empty]));
            }

            foreach (var route in routes)
            {
                foreach (var map in maps)
                {
                    Add(EndpointKind.RazorPage, string.Empty, RouteNode.Join([map.Node.Route, route]), page.File.Name,
                        _startup.Policies.Decide([.. facts, .. map.Node.AllFacts]), [.. notes, .. Notes(map.Node)], page.File.Path, page.Line ?? 1);
                }

                if (maps.Count == 0)
                {
                    Add(EndpointKind.RazorPage, string.Empty, route, page.File.Name,
                        _startup.Policies.Decide([.. facts, new AuthFact(AuthFactKind.Unclear, "No MapRazorPages() was found: how pages are added isn't known")]), notes, page.File.Path, page.Line ?? 1);
                }
            }
        }
    }

    private static bool Covers(PageRule rule, string? area, string path)
    {
        if (rule.Path is null)
        {
            return true;
        }

        if (!string.Equals(rule.Area, area, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var wanted = rule.Path.TrimEnd('/');
        return rule.IsFolder
            ? wanted.Length == 0 || path.StartsWith(wanted + "/", StringComparison.OrdinalIgnoreCase)
            : string.Equals(path, wanted, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------ Blazor

    private static readonly string[] s_componentBases = ["ComponentBase", "LayoutComponentBase", "OwningComponentBase"];

    private sealed record BlazorPage(EndpointProject Project, IReadOnlyList<string> Routes, string Name, List<AuthFact> Facts, List<string> Notes, string File, int Line);

    private sealed record Decided(BlazorPage Page, RouteNode? Node, (EndpointAccess Access, List<string> Reasons, List<string> Notes) Decision, bool ByServer);

    private void AddBlazorPages()
    {
        var pages = BlazorPages().ToList();
        if (pages.Count == 0)
        {
            return;
        }

        var razor = _projects.SelectMany(p => p.Files).Where(f => f.Path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase)).ToList();
        var routers = razor.Where(f => f.Text.Contains("<Router", StringComparison.Ordinal)).Select(Razor).Where(r => RouterPattern.IsMatch(r.Text)).ToList();
        // AuthorizeRouteView checks [Authorize] when the page changes without asking the server; RouteView doesn't.
        bool? routerChecks = routers.Count == 0 ? null : routers.TrueForAll(r => r.Text.Contains("<AuthorizeRouteView", StringComparison.Ordinal));
        var isInteractive = routers.Exists(r => r.Text.Contains("@rendermode", StringComparison.Ordinal)
            || razor.Exists(f => Regex.IsMatch(Razor(f).Text, $@"<{Regex.Escape(Path.GetFileNameWithoutExtension(r.File.Name))}\b[^>]*@rendermode")));

        var maps = _startup.Mappings.Where(m => m.Kind == MapKind.RazorComponents).ToList();
        var hubs = _startup.Mappings.Where(m => m.Kind == MapKind.BlazorHub).ToList();
        var fallbacks = _startup.Mappings.Where(m => m.Kind == MapKind.FallbackPage).ToList();
        var decided = new List<Decided>();
        foreach (var page in pages)
        {
            var served = maps.Select(m => (Map: m, Serves: Serves(m, page.Project))).Where(m => m.Serves != false).ToList();
            foreach (var (map, serves) in served)
            {
                List<AuthFact> facts = [.. page.Facts, .. map.Node.AllFacts];
                if (serves is null)
                {
                    facts.Add(new AuthFact(AuthFactKind.Unclear, $"Whether the server knows the pages of {page.Project.Name} can't be read from AddAdditionalAssemblies()"));
                }

                var decision = _startup.Policies.Decide(facts);
                if (serves is null && decision.Access == EndpointAccess.Protected)
                {
                    decision = (EndpointAccess.Unknown, [facts[^1].Text], decision.Notes);
                }

                decided.Add(new Decided(page, map.Node, decision, true));
            }

            if (served.Count == 0)
            {
                decided.Add(hubs.Count > 0 ? ByHub(page, routerChecks, hubs, fallbacks) : InBrowser(page, routerChecks, maps.Count > 0));
            }
        }

        var hasOpenPage = decided.Exists(d => d.Decision.Access != EndpointAccess.Protected);
        foreach (var (page, node, first, byServer) in decided)
        {
            var decision = first;
            if (byServer && isInteractive && decision.Access == EndpointAccess.Protected)
            {
                // The server checks the first page; from there on, the router moves between pages by itself.
                var byAttribute = _startup.Policies.Decide(page.Facts, useFallback: false).Access == EndpointAccess.Protected;
                if (byAttribute ? routerChecks != true : hasOpenPage)
                {
                    decision = (EndpointAccess.Unknown, [
                        byAttribute ? "The server checks it when it is opened by its address, but the Router has no AuthorizeRouteView: moving to it inside the app checks nothing"
                            : "The server only checks it when it is opened by its address; moving to it from an open page inside the app checks nothing. An [Authorize] on the page would", .. decision.Reasons], decision.Notes);
                }
            }

            foreach (var route in page.Routes)
            {
                Add(EndpointKind.BlazorPage, string.Empty, RouteNode.Join([node?.Route ?? string.Empty, route]), page.Name, decision,
                    node is null ? page.Notes : [.. page.Notes, .. Notes(node)], page.File, page.Line);
            }
        }
    }

    [GeneratedRegex(@"<Router\b")]
    private static partial Regex RouterPattern { get; }

    private IEnumerable<BlazorPage> BlazorPages()
    {
        foreach (var file in _projects.SelectMany(p => p.Files).Where(f => f.Path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase)))
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (file.Name.Equals("_Imports.razor", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var source = Razor(file);
            var routes = source.Routes.Concat(Attributes(source.Attributes, "Route").Select(a => Argument(a) ?? "/")).ToList();
            if (routes.Count == 0)
            {
                continue;
            }

            var notes = new List<string>();
            if (source.Text.Contains("<AuthorizeView", StringComparison.Ordinal))
            {
                notes.Add("It has an AuthorizeView: that hides a part of the page, it doesn't protect it.");
            }

            yield return new BlazorPage(file.Project, routes, file.Name, PageFacts(source, source.Inherits, s_componentBases), notes, file.Path,
                source.Line ?? 1);
        }

        // Components written in C# only.
        foreach (var type in _index.TypeNames.ToList().SelectMany(n => _index.All(n)))
        {
            var routes = Attributes(type.Attributes, "Route").ToList();
            if (routes.Count > 0 && _index.Bases(type, out _, out var outside).Count > 0 && outside.Any(s_componentBases.Contains)
                && !type.Project.Files.Any(f => f.Name.Equals(type.Name + ".razor", StringComparison.OrdinalIgnoreCase)))
            {
                yield return new BlazorPage(type.Project, [.. routes.Select(r => Argument(r) ?? "/")], type.Name, TypeFacts(type, s_componentBases), [],
                    type.Declarations[0].SyntaxTree.FilePath, Line(type.Declarations[0]));
            }
        }
    }

    /// <summary>MapRazorComponents gives the pages of a project their own endpoints on the server. Null: can't tell.</summary>
    private bool? Serves(Mapping map, EndpointProject project)
    {
        // The root component is often only a .razor file, which the index of types doesn't have.
        EndpointProject? ProjectOf(TypeSyntax? type)
        {
            var name = SourceIndex.SimpleName(type);
            if (type is QualifiedNameSyntax qualified && _projects.Where(p => p.Name == qualified.Left.ToString()).ToList() is [var byNamespace])
            {
                return byNamespace;
            }

            var owners = _index.All(name).Select(t => t.Project)
                .Concat(_projects.Where(p => p.Files.Any(f => f.Name == name + ".razor"))).Distinct().ToList();
            if (owners.Count > 1 && type is QualifiedNameSyntax { Left: var space })
            {
                owners.RemoveAll(p => !space.ToString().StartsWith(p.Name, StringComparison.Ordinal));
            }

            return owners.Count == 1 ? owners[0] : name == "_Imports" || owners.Count == 0 ? null : owners.Contains(_host) && type is not QualifiedNameSyntax ? _host : null;
        }

        if ((ProjectOf(map.Type) ?? _host) == project)
        {
            return true;
        }

        var more = map.MoreAssemblies.Select(ProjectOf).ToList();
        return more.Contains(project) ? true : more.Contains(null) ? null : false;
    }

    /// <summary>Blazor Server before .NET 8: one page and one connection serve every component, and only the router looks at [Authorize].</summary>
    private Decided ByHub(BlazorPage page, bool? routerChecks, List<Mapping> hubs, List<Mapping> fallbacks)
    {
        var own = _startup.Policies.Decide(page.Facts, useFallback: false);
        if (own.Access == EndpointAccess.Protected)
        {
            return new Decided(page, null, routerChecks switch
            {
                true => own,
                false => (EndpointAccess.NotDefined, ["Its [Authorize] has no effect: the Router uses RouteView, and only AuthorizeRouteView checks it"], own.Notes),
                null => (EndpointAccess.Unknown, ["The Router wasn't found, and only its AuthorizeRouteView checks [Authorize]"], own.Notes),
            }, false);
        }

        if (own.Access != EndpointAccess.NotDefined)
        {
            return new Decided(page, null, own, false);
        }

        // Without rules of its own, it is as protected as the connection and the page that starts it.
        var around = hubs.Concat(fallbacks).Select(m =>
        {
            var file = m.Kind == MapKind.FallbackPage ? _projects.SelectMany(p => p.Files).FirstOrDefault(f => f.Name.Equals(m.Node.Prefix.Trim('/') + ".cshtml", StringComparison.OrdinalIgnoreCase)) : null;
            return _startup.Policies.Decide([.. m.Node.AllFacts, .. file is null ? [] : PageFacts(Razor(file), Razor(file).Model, ["PageModel", "Page"])]);
        }).ToList();
        return new Decided(page, null, around.TrueForAll(a => a.Access == EndpointAccess.Protected)
            ? (EndpointAccess.Protected, ["The Blazor connection and the page that starts it need a login", .. around.SelectMany(a => a.Reasons).Distinct()], own.Notes)
            : around.Exists(a => a.Access == EndpointAccess.Unknown)
                ? (EndpointAccess.Unknown, [.. around.Where(a => a.Access == EndpointAccess.Unknown).SelectMany(a => a.Reasons).Distinct()], own.Notes) : own, false);
    }

    /// <summary>The page only exists in the browser: what it shows has to be protected in the API it calls.</summary>
    private Decided InBrowser(BlazorPage page, bool? routerChecks, bool hasServer)
    {
        var own = _startup.Policies.Decide(page.Facts, useFallback: false);
        if (!page.Project.IsBrowser && !_projects.Any(p => p.IsBrowser))
        {
            var why = hasServer ? $"No AddAdditionalAssemblies() adds the pages of {page.Project.Name} to the server" : "No MapRazorComponents() or MapBlazorHub() was found: how its pages are served isn't known";
            return new Decided(page, null, own.Access == EndpointAccess.Anonymous ? own : (EndpointAccess.Unknown, [why, .. own.Access == EndpointAccess.NotDefined ? [] : own.Reasons], own.Notes), false);
        }

        const string Api = "It runs in the browser: the API it calls has to check the user too.";
        return new Decided(page, null, own.Access switch
        {
            EndpointAccess.Protected when routerChecks == true => (EndpointAccess.BrowserOnly, own.Reasons, [.. own.Notes, Api]),
            EndpointAccess.Protected when routerChecks == false => (EndpointAccess.NotDefined, ["Its [Authorize] has no effect: the Router uses RouteView, and only AuthorizeRouteView checks it"], [.. own.Notes, Api]),
            EndpointAccess.Protected => (EndpointAccess.Unknown, ["The Router wasn't found, and only its AuthorizeRouteView checks [Authorize]"], [.. own.Notes, Api]),
            _ => (own.Access, own.Reasons, [.. own.Notes, Api]),
        }, false);
    }
}
