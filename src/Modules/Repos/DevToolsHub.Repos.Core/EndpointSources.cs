using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DevToolsHub.Repos.Core;

/// <summary>A project whose source can hold endpoints, with its files; each is parsed only when needed, once.</summary>
internal sealed partial class EndpointProject
{
    private static readonly HashSet<string> s_skipped = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", "node_modules", "wwwroot", "TestResults" };

    private readonly ProjectInfo _info;
    private readonly List<string> _references = [];
    private readonly Dictionary<string, SourceFile> _files = new(StringComparer.OrdinalIgnoreCase);
    private bool? _hasEntryPoint;

    private EndpointProject(string path)
    {
        Path = path;
        Folder = System.IO.Path.GetDirectoryName(path)!;
        _info = ProjectInventory.Read(path);
        var frameworkReference = false;
        try
        {
            var root = XDocument.Load(path).Root!;
            foreach (var item in root.Descendants())
            {
                var include = ((string?)item.Attribute("Include"))?.Replace('\\', System.IO.Path.DirectorySeparatorChar);
                switch (item.Name.LocalName)
                {
                    case "ProjectReference" when include is not null && !include.Contains("$(", StringComparison.Ordinal):
                        _references.Add(System.IO.Path.GetFullPath(System.IO.Path.Combine(Folder, include)));
                        break;
                    case "FrameworkReference":
                        frameworkReference |= include == "Microsoft.AspNetCore.App";
                        break;
                    case "Compile" or "Content" when item.Attribute("Remove") is not null:
                        Notices.Add($"{Name} leaves files out of its build (<{item.Name.LocalName} Remove>): they are read here all the same.");
                        break;
                    case "Compile" when include is not null:
                        Notices.Add($"{Name} takes {include} from outside its folder: it isn't read.");
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or ArgumentException)
        {
            Notices.Add($"Couldn't read all of {System.IO.Path.GetFileName(path)}: {ex.Message}");
        }

        IsBrowser = _info.Sdk.Contains("BlazorWebAssembly", StringComparison.OrdinalIgnoreCase);
        IsWeb = _info.SdkStyle && (frameworkReference || IsBrowser || _info.Sdk.Contains("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase)
                                   || _info.Sdk.Contains("Microsoft.NET.Sdk.Razor", StringComparison.OrdinalIgnoreCase));
    }

    public string Path { get; }

    public string Folder { get; }

    public string Name => _info.Name;

    public bool IsWeb { get; }

    /// <summary>Blazor WebAssembly: its code runs in the user's browser.</summary>
    public bool IsBrowser { get; }

    public bool IsTest => _info.IsTestProject;

    public bool IsSdkStyle => _info.SdkStyle;

    /// <summary>A web project of .NET Framework (System.Web), which isn't read.</summary>
    public bool IsLegacyWeb => !_info.SdkStyle && _info.Error is null && File.ReadAllText(Path).Contains("System.Web", StringComparison.Ordinal);

    public List<string> Notices { get; } = [];

    public IReadOnlyCollection<SourceFile> Files => _files.Values;

    public IEnumerable<string> Packages => _info.Packages.Select(p => p.Id);

    public bool HasPackage(string start) => _info.Packages.Any(p => p.Id.StartsWith(start, StringComparison.OrdinalIgnoreCase));

    /// <summary>It is an app, not a library.</summary>
    public bool HasEntryPoint => _hasEntryPoint ??= _files.Values.Any(f => f.IsCode && EntryPattern.IsMatch(f.Text)
        && (f.Root.Members.OfType<GlobalStatementSyntax>().Any() || Main(f) is not null));

    public static MethodDeclarationSyntax? Main(SourceFile file) => file.Root.DescendantNodes(n => n is not BlockSyntax).OfType<MethodDeclarationSyntax>()
        .FirstOrDefault(m => m.Identifier.ValueText == "Main" && m.Modifiers.Any(SyntaxKind.StaticKeyword));

    [GeneratedRegex(@"\bMain\s*\(|CreateBuilder|CreateSlimBuilder|CreateEmptyBuilder|CreateApplicationBuilder|CreateEmptyApplicationBuilder|CreateDefault|CreateHostBuilder|WebApplication\b|WebHostBuilder|new ServiceCollection\b|new HostBuilder\b")]
    private static partial Regex EntryPattern { get; }

    /// <summary>The project and every one it references, also through others.</summary>
    public IReadOnlyList<EndpointProject> Closure(IReadOnlyList<EndpointProject> all)
    {
        var found = new List<EndpointProject> { this };
        for (var i = 0; i < found.Count; i++)
        {
            foreach (var reference in found[i]._references)
            {
                if (all.FirstOrDefault(p => string.Equals(p.Path, reference, StringComparison.OrdinalIgnoreCase)) is { } project)
                {
                    if (!found.Contains(project))
                    {
                        found.Add(project);
                    }
                }
                else
                {
                    var notice = $"{System.IO.Path.GetFileName(reference)}, which {found[i].Name} references, isn't a C# project of this folder: it isn't read.";
                    if (!found[i].Notices.Contains(notice))
                    {
                        found[i].Notices.Add(notice);
                    }
                }
            }
        }

        return found;
    }

    /// <summary>Every C# project under a folder. <paramref name="legacy"/> gets the System.Web ones.</summary>
    public static IReadOnlyList<EndpointProject> Find(string root, CancellationToken cancellationToken, out IReadOnlyList<string> legacy)
    {
        var old = new List<string>();
        var paths = Walk(root, ".csproj", null, cancellationToken).ToList();
        var folders = paths.Select(p => System.IO.Path.GetDirectoryName(p)!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var projects = new List<EndpointProject>();
        foreach (var path in paths)
        {
            var project = new EndpointProject(path);
            if (!project._info.SdkStyle)
            {
                if (project.IsLegacyWeb)
                {
                    old.Add(path);
                }

                continue;
            }

            foreach (var file in Walk(project.Folder, null, folders, cancellationToken))
            {
                project._files[file] = new SourceFile(file, project);
            }

            projects.Add(project);
        }

        legacy = old;
        return projects;
    }

    /// <summary>One project and every one it references, also through others, without looking at the rest of the workspace.</summary>
    public static IReadOnlyList<EndpointProject> Load(string path, CancellationToken cancellationToken)
    {
        var projects = Load([path], cancellationToken);
        return projects[0].Closure(projects);
    }

    /// <summary>These projects, in this order, and then the ones they reference, also through others.</summary>
    public static IReadOnlyList<EndpointProject> Load(IEnumerable<string> paths, CancellationToken cancellationToken)
    {
        var projects = new List<EndpointProject>();
        var pending = new Queue<string>(paths.Select(System.IO.Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase));
        var seen = new HashSet<string>(pending, StringComparer.OrdinalIgnoreCase);
        while (pending.TryDequeue(out var next))
        {
            var project = new EndpointProject(next);
            var folders = Walk(project.Folder, ".csproj", null, cancellationToken).Select(p => System.IO.Path.GetDirectoryName(p)!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Walk(project.Folder, null, folders, cancellationToken))
            {
                project._files[file] = new SourceFile(file, project);
            }

            projects.Add(project);
            foreach (var reference in project._references.Where(r => r.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) && File.Exists(r) && seen.Add(r)))
            {
                pending.Enqueue(reference);
            }
        }

        return projects;
    }

    // Not FolderWalker: that skips folders such as "Packages" or "dist", and an endpoint left out would go unnoticed.
    private static IEnumerable<string> Walk(string root, string? extension, HashSet<string>? otherProjects, CancellationToken cancellationToken)
    {
        var pending = new Stack<string>([root]);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var folder = pending.Pop();
            string[] files;
            DirectoryInfo[] children;
            try
            {
                files = Directory.GetFiles(folder);
                children = new DirectoryInfo(folder).GetDirectories();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files.Order(StringComparer.OrdinalIgnoreCase))
            {
                var own = System.IO.Path.GetExtension(file);
                if (extension is not null ? own.Equals(extension, StringComparison.OrdinalIgnoreCase)
                    : own.ToUpperInvariant() is ".CS" or ".RAZOR" or ".CSHTML")
                {
                    yield return file;
                }
            }

            foreach (var child in children)
            {
                if (!s_skipped.Contains(child.Name) && !child.Name.StartsWith('.') && child.LinkTarget is null
                    && otherProjects?.Contains(child.FullName) != true)
                {
                    pending.Push(child.FullName);
                }
            }
        }
    }

    /// <summary>The symbols #if sees in a Release build of the project.</summary>
    public IReadOnlyList<string> Symbols
    {
        get
        {
            var symbols = new List<string> { "RELEASE", "NET", "NETCOREAPP" };
            var version = _info.TargetFrameworks.Select(f => VersionPattern.Match(f)).Where(m => m.Success)
                .Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).DefaultIfEmpty(11).Max();
            symbols.Add($"NET{version}_0");
            symbols.AddRange(Enumerable.Range(5, Math.Max(0, version - 4)).Select(v => $"NET{v}_0_OR_GREATER"));
            return symbols;
        }
    }

    [GeneratedRegex(@"^net(\d{1,2})\.0")]
    private static partial Regex VersionPattern { get; }
}

/// <summary>A .cs, .razor or .cshtml file.</summary>
internal sealed partial class SourceFile(string path, EndpointProject project)
{
    private string? _text;
    private CompilationUnitSyntax? _root;
    private IReadOnlyList<string>? _declaredNames;

    public string Path { get; } = path;

    public EndpointProject Project { get; } = project;

    public string Name => System.IO.Path.GetFileName(Path);

    public bool IsCode => Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    /// <summary>Why the file couldn't be read, or null.</summary>
    public string? Error { get; private set; }

    public string Text
    {
        get
        {
            if (_text is null)
            {
                try
                {
                    _text = File.ReadAllText(Path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _text = string.Empty;
                    Error = ex.Message;
                }
            }

            return _text;
        }
    }

    public bool IsParsed => _root is not null;

    /// <summary>The syntax of a .cs file.</summary>
    public CompilationUnitSyntax Root
    {
        get
        {
            if (_root is null)
            {
                var options = new CSharpParseOptions(LanguageVersion.Preview, DocumentationMode.None, preprocessorSymbols: Project.Symbols);
                _root = CSharpSyntaxTree.ParseText(Text, options, Path).GetCompilationUnitRoot();
                if (_root.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error))
                {
                    Error = "it has code this app doesn't understand";
                }
            }

            return _root;
        }
    }

    /// <summary>The types this file seems to declare; a name too many only costs a parse.</summary>
    public IReadOnlyList<string> DeclaredNames => _declaredNames ??= [.. DeclarationPattern.Matches(Text).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal)];

    [GeneratedRegex(@"\b(?:class|interface|record|struct)\s+@?(\w+)")]
    private static partial Regex DeclarationPattern { get; }
}

/// <summary>A type of the solution, with all its partial declarations.</summary>
internal sealed record SourceType(string Name, string Namespace, EndpointProject Project, IReadOnlyList<TypeDeclarationSyntax> Declarations)
{
    /// <summary>The names in its base list, without namespaces and type arguments.</summary>
    public IEnumerable<string> BaseNames => BaseTypes.Select(SourceIndex.SimpleName);

    public IEnumerable<TypeSyntax> BaseTypes => Declarations.SelectMany(d => d.BaseList?.Types ?? []).Select(b => b.Type);

    public IEnumerable<AttributeSyntax> Attributes => Declarations.SelectMany(d => d.AttributeLists).SelectMany(l => l.Attributes);

    public IEnumerable<MethodDeclarationSyntax> Methods => Declarations.SelectMany(d => d.Members).OfType<MethodDeclarationSyntax>();

    public bool Has(SyntaxKind modifier) => Declarations.Any(d => d.Modifiers.Any(modifier));
}

/// <param name="IsAmbiguous">More than one type of the solution has the name, and the code doesn't say which.</param>
internal readonly record struct TypeLookup(SourceType? Type, bool IsAmbiguous)
{
    public bool IsNone => Type is null && !IsAmbiguous;
}

/// <summary>Finds types and constants by name in an app's projects.</summary>
internal sealed class SourceIndex
{
    private readonly Dictionary<string, List<SourceFile>> _filesByType = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<SourceType>> _types = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EndpointProject> _projectOf = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _globalUsings = new(StringComparer.Ordinal);

    public SourceIndex(IReadOnlyList<EndpointProject> projects)
    {
        foreach (var file in projects.SelectMany(p => p.Files).Where(f => f.IsCode))
        {
            _projectOf[file.Path] = file.Project;
            foreach (var name in file.DeclaredNames)
            {
                if (!_filesByType.TryGetValue(name, out var files))
                {
                    _filesByType[name] = files = [];
                }

                files.Add(file);
            }

            if (file.Text.Contains("global using", StringComparison.Ordinal))
            {
                _globalUsings.UnionWith(file.Root.Usings.Where(u => u.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword)).Select(u => u.NamespaceOrType.ToString()));
            }
        }
    }

    public IEnumerable<string> TypeNames => _filesByType.Keys;

    public EndpointProject? ProjectOf(SyntaxNode node) => _projectOf.GetValueOrDefault(node.SyntaxTree.FilePath);

    /// <summary>"Shop.Books&lt;T&gt;" is "Books".</summary>
    public static string SimpleName(SyntaxNode? name) => name switch
    {
        QualifiedNameSyntax q => q.Right.Identifier.ValueText,
        AliasQualifiedNameSyntax a => a.Name.Identifier.ValueText,
        SimpleNameSyntax s => s.Identifier.ValueText,
        MemberAccessExpressionSyntax m => m.Name.Identifier.ValueText,
        NullableTypeSyntax n => SimpleName(n.ElementType),
        null => string.Empty,
        _ => name.ToString(),
    };

    public static string NamespaceOf(SyntaxNode node) =>
        string.Join('.', node.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(n => n.Name.ToString()));

    /// <summary>All the types of the solution with that name.</summary>
    public IReadOnlyList<SourceType> All(string name)
    {
        if (_types.TryGetValue(name, out var types))
        {
            return types;
        }

        var declarations = (_filesByType.GetValueOrDefault(name) ?? [])
            .SelectMany(f => f.Root.DescendantNodes(n => n is not BaseMethodDeclarationSyntax and not StatementSyntax).OfType<TypeDeclarationSyntax>()
                .Where(d => d.Identifier.ValueText == name).Select(d => (File: f, Declaration: d)));
        return _types[name] =
        [
            .. declarations.GroupBy(d => (d.File.Project, Space: NamespaceOf(d.Declaration), Arity: d.Declaration.TypeParameterList?.Parameters.Count ?? 0,
                    Outer: string.Join('.', d.Declaration.Ancestors().OfType<TypeDeclarationSyntax>().Select(t => t.Identifier.ValueText))))
                .Select(g => new SourceType(name, g.Key.Space, g.Key.Project, [.. g.Select(d => d.Declaration)])),
        ];
    }

    /// <summary>The type a name means where it is used; <paramref name="usings"/> adds the ones of a Razor file.</summary>
    public TypeLookup Find(string name, SyntaxNode? usedAt, IEnumerable<string>? usings = null)
    {
        var types = All(name);
        if (types.Count <= 1)
        {
            return new TypeLookup(types.Count == 1 ? types[0] : null, false);
        }

        var candidates = types.ToList();
        if (usedAt is not null)
        {
            var arity = (usedAt as GenericNameSyntax ?? (usedAt as QualifiedNameSyntax)?.Right as GenericNameSyntax)?.TypeArgumentList.Arguments.Count ?? 0;
            Narrow(candidates, t => (t.Declarations[0].TypeParameterList?.Parameters.Count ?? 0) == arity);
            var qualifier = usedAt switch
            {
                QualifiedNameSyntax q => q.Left.ToString(),
                AttributeSyntax { Name: QualifiedNameSyntax q } => q.Left.ToString(),
                _ => null,
            };
            if (qualifier is not null)
            {
                Narrow(candidates, t => t.Namespace.EndsWith(qualifier, StringComparison.Ordinal));
            }

            var own = NamespaceOf(usedAt);
            for (var space = own; candidates.Count > 1 && space.Length > 0; space = space.Contains('.', StringComparison.Ordinal) ? space[..space.LastIndexOf('.')] : string.Empty)
            {
                Narrow(candidates, t => t.Namespace == space);
            }
        }

        if (candidates.Count > 1)
        {
            var imported = (usedAt?.SyntaxTree.GetRoot().DescendantNodes(n => n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax)
                .OfType<UsingDirectiveSyntax>().Select(u => u.NamespaceOrType.ToString()) ?? []).Concat(usings ?? []).Concat(_globalUsings).ToHashSet(StringComparer.Ordinal);
            Narrow(candidates, t => imported.Contains(t.Namespace));
        }

        return candidates.Count == 1 ? new TypeLookup(candidates[0], false) : new TypeLookup(null, true);
    }

    /// <summary>The code can use what a namespace has without naming it.</summary>
    public bool Sees(SyntaxNode usedAt, string space) =>
        space.Length == 0 || (NamespaceOf(usedAt) + ".").StartsWith(space + ".", StringComparison.Ordinal) || _globalUsings.Contains(space)
        || usedAt.SyntaxTree.GetRoot().DescendantNodes(n => n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax).OfType<UsingDirectiveSyntax>().Any(u => u.NamespaceOrType.ToString() == space);

    private static void Narrow(List<SourceType> candidates, Func<SourceType, bool> fits)
    {
        if (candidates.Count > 1 && candidates.Exists(t => fits(t)))
        {
            candidates.RemoveAll(t => !fits(t));
        }
    }

    /// <summary>The type and what it derives from in the solution, nearest first (interfaces included).</summary>
    /// <param name="ambiguous">A base has a name more than one type has.</param>
    /// <param name="outside">Bases that come from .NET or a package.</param>
    public IReadOnlyList<SourceType> Bases(SourceType type, out bool ambiguous, out IReadOnlyList<string> outside)
    {
        ambiguous = false;
        var found = new List<SourceType> { type };
        var others = new List<string>();
        for (var i = 0; i < found.Count; i++)
        {
            foreach (var name in found[i].BaseTypes)
            {
                var lookup = Find(SimpleName(name), name);
                ambiguous |= lookup.IsAmbiguous;
                if (lookup.Type is null)
                {
                    others.Add(SimpleName(name));
                }
                else if (!found.Exists(f => f.Declarations[0] == lookup.Type.Declarations[0]))
                {
                    found.Add(lookup.Type);
                }
            }
        }

        outside = others;
        return found;
    }

    /// <summary>The text an expression surely has: literals, constants, nameof, and those put together. Null otherwise.</summary>
    public string? Text(ExpressionSyntax expression) => Text(expression, null, 0);

    public string? Text(ExpressionSyntax expression, Func<string, string?>? variable, int depth = 0)
    {
        if (depth > 12)
        {
            return null;
        }

        switch (expression)
        {
            case LiteralExpressionSyntax literal:
                return literal.IsKind(SyntaxKind.NullLiteralExpression) || literal.IsKind(SyntaxKind.DefaultLiteralExpression) ? null : literal.Token.ValueText;
            case ParenthesizedExpressionSyntax inner:
                return Text(inner.Expression, variable, depth + 1);
            case BinaryExpressionSyntax sum when sum.IsKind(SyntaxKind.AddExpression):
                return Text(sum.Left, variable, depth + 1) is { } left && Text(sum.Right, variable, depth + 1) is { } right ? left + right : null;
            case InterpolatedStringExpressionSyntax interpolated:
                var parts = interpolated.Contents.Select(c => c switch
                {
                    InterpolatedStringTextSyntax text => text.TextToken.ValueText.Replace("{{", "{", StringComparison.Ordinal).Replace("}}", "}", StringComparison.Ordinal),
                    InterpolationSyntax { FormatClause: null, AlignmentClause: null } hole => Text(hole.Expression, variable, depth + 1),
                    _ => null,
                }).ToList();
                return parts.Contains(null) ? null : string.Concat(parts);
            case InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "nameof" }, ArgumentList.Arguments: [var of] }:
                return SimpleName(of.Expression);
            case IdentifierNameSyntax name:
                if (variable?.Invoke(name.Identifier.ValueText) is { } value)
                {
                    return value;
                }

                foreach (var owner in name.Ancestors().OfType<TypeDeclarationSyntax>())
                {
                    foreach (var type in All(owner.Identifier.ValueText).Where(t => t.Declarations.Contains(owner)))
                    {
                        if (Constant(type, name.Identifier.ValueText, depth) is { } constant)
                        {
                            return constant;
                        }
                    }
                }

                return null;
            case MemberAccessExpressionSyntax member:
                var lookup = Find(SimpleName(member.Expression), member);
                return lookup.Type is null ? null : Constant(lookup.Type, member.Name.Identifier.ValueText, depth);
            default:
                return null;
        }
    }

    private string? Constant(SourceType type, string name, int depth)
    {
        foreach (var declaring in Bases(type, out _, out _))
        {
            foreach (var field in declaring.Declarations.SelectMany(d => d.Members).OfType<FieldDeclarationSyntax>())
            {
                if ((field.Modifiers.Any(SyntaxKind.ConstKeyword) || (field.Modifiers.Any(SyntaxKind.StaticKeyword) && field.Modifiers.Any(SyntaxKind.ReadOnlyKeyword)))
                    && field.Declaration.Variables.FirstOrDefault(v => v.Identifier.ValueText == name)?.Initializer is { } initializer)
                {
                    return Text(initializer.Value, null, depth + 1);
                }
            }
        }

        return null;
    }
}
