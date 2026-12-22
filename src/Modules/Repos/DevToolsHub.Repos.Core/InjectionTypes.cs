using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DevToolsHub.Repos.Core;

/// <summary>A type as a service: <paramref name="Id"/> is the same wherever it is written.</summary>
/// <param name="Name">How it is shown: "IRepository&lt;Book&gt;".</param>
/// <param name="OpenId">Of a generic type, the same with any type arguments; the type itself otherwise.</param>
/// <param name="Known">The name in <see cref="InjectionCatalog"/>: with the number of its type arguments.</param>
/// <param name="Type">The type of the solution, or null when it comes from .NET or a package.</param>
/// <param name="IsSure">False when the code doesn't say which type the name means.</param>
/// <param name="IsOpen">typeof(IRepository&lt;&gt;): any type arguments.</param>
/// <param name="HasParameter">It depends on a type argument of the class around it.</param>
internal sealed record ServiceRef(string Name, string Id, string OpenId, string Known, SourceType? Type, bool IsSure, bool IsOpen, bool HasParameter, IReadOnlyList<ServiceRef> Arguments)
{
    public bool IsBasic { get; init; }

    public static ServiceRef Plain(string name, bool isBasic = false) => new(name, name, name, name, null, true, false, false, []) { IsBasic = isBasic };

    /// <summary>DbContextOptions&lt;T&gt; and the like, for a type already found.</summary>
    public static ServiceRef Generic(string name, ServiceRef argument) =>
        new($"{name}<{argument.Name}>", $"{name}`1<{argument.Id}>", name + "`1", name + "`1", null, argument.IsSure, false, argument.HasParameter, [argument]);

    /// <summary>A registration of this type answers when <paramref name="asked"/> is asked for.</summary>
    public bool Answers(ServiceRef asked) => Id == asked.Id || (IsOpen && OpenId == asked.OpenId);
}

/// <summary>Tells which type a name means.</summary>
internal sealed class ServiceTypes
{
    private readonly SourceIndex _index;
    private readonly Dictionary<string, NameSyntax> _globalAliases = new(StringComparer.Ordinal);
    private readonly Dictionary<EndpointProject, List<string>> _projectUsings = [];

    public ServiceTypes(IReadOnlyList<EndpointProject> projects, SourceIndex index)
    {
        _index = index;
        foreach (var project in projects)
        {
            _projectUsings[project] = [.. ReadUsings(project)];
            foreach (var alias in project.Files.Where(f => f.IsCode && f.Text.Contains("global using", StringComparison.Ordinal)).SelectMany(f => f.Root.Usings)
                         .Where(u => u.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword) && u.Alias is not null && u.NamespaceOrType is NameSyntax))
            {
                _globalAliases[alias.Alias!.Name.Identifier.ValueText] = (NameSyntax)alias.NamespaceOrType;
            }
        }
    }

    /// <summary>The &lt;Using Include&gt; items of a project and of the Directory.Build.props above it.</summary>
    private static IEnumerable<string> ReadUsings(EndpointProject project)
    {
        var files = new List<string> { project.Path };
        for (var folder = new DirectoryInfo(project.Folder); folder is not null; folder = folder.Parent)
        {
            if (Path.Combine(folder.FullName, "Directory.Build.props") is var props && File.Exists(props))
            {
                files.Add(props);
            }
        }

        foreach (var file in files)
        {
            List<string?> found;
            try
            {
                found = [.. XDocument.Load(file).Descendants().Where(e => e.Name.LocalName == "Using" && e.Attribute("Alias") is null).Select(e => (string?)e.Attribute("Include"))];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
            {
                continue;
            }

            foreach (var name in found.OfType<string>())
            {
                yield return name;
            }
        }
    }

    public ServiceRef Resolve(TypeSyntax type, IReadOnlyCollection<string>? usings = null, EndpointProject? project = null) => Resolve(type, usings, project, 0);

    private ServiceRef Resolve(TypeSyntax type, IReadOnlyCollection<string>? usings, EndpointProject? project, int depth)
    {
        switch (type)
        {
            case NullableTypeSyntax nullable:
                return Resolve(nullable.ElementType, usings, project, depth);
            case PredefinedTypeSyntax basic:
                return ServiceRef.Plain(basic.Keyword.ValueText, true);
            case not NameSyntax:
                return ServiceRef.Plain(AuthReader.Flat(type.ToString())) with { HasParameter = UsesParameter(type) };
        }

        var name = SourceIndex.SimpleName(type);
        if (type is IdentifierNameSyntax && depth < 5)
        {
            if (IsParameter(type, name))
            {
                return ServiceRef.Plain(name) with { HasParameter = true };
            }

            var alias = type.SyntaxTree.GetRoot().DescendantNodes(n => n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax).OfType<UsingDirectiveSyntax>()
                .FirstOrDefault(u => u.Alias?.Name.Identifier.ValueText == name)?.NamespaceOrType ?? _globalAliases.GetValueOrDefault(name);
            if (alias is NameSyntax)
            {
                return Resolve(alias, usings, project, depth + 1);
            }
        }

        var generic = type as GenericNameSyntax ?? (type as QualifiedNameSyntax)?.Right as GenericNameSyntax ?? (type as AliasQualifiedNameSyntax)?.Name as GenericNameSyntax;
        var given = generic?.TypeArgumentList.Arguments.ToList() ?? [];
        var isOpen = given.Count > 0 && given.TrueForAll(a => a is OmittedTypeArgumentSyntax);
        List<ServiceRef> arguments = isOpen ? [] : [.. given.Select(a => Resolve(a, usings, project, depth))];
        var known = given.Count == 0 ? name : $"{name}`{given.Count}";
        project ??= _index.ProjectOf(type);
        var seen = (usings ?? []).Concat(project is null ? [] : _projectUsings.GetValueOrDefault(project) ?? []).ToList();

        var lookup = _index.Find(name, type, seen);
        var found = lookup.Type;
        var isSure = !lookup.IsAmbiguous;
        if (found is not null)
        {
            var isVisible = type is QualifiedNameSyntax || found.Declarations[0].Parent is TypeDeclarationSyntax || seen.Contains(found.Namespace) || _index.Sees(type, found.Namespace);
            if ((found.Declarations[0].TypeParameterList?.Parameters.Count ?? 0) != given.Count || (!isVisible && InjectionCatalog.IsNamed(known))
                || (type is QualifiedNameSyntax { Left: var left } && found.Declarations[0].Parent is not TypeDeclarationSyntax && !EndsWith(found.Namespace, left.ToString())))
            {
                // One of .NET with the same name as one of the solution.
                found = null;
            }
            else
            {
                isSure = isVisible;
            }
        }
        else if (lookup.IsAmbiguous && InjectionCatalog.IsNamed(known) && !_index.All(name).Any(t => seen.Contains(t.Namespace) || _index.Sees(type, t.Namespace)))
        {
            isSure = true;
        }

        var id = found is null ? known : $"{found.Namespace}.{string.Concat(found.Declarations[0].Ancestors().OfType<TypeDeclarationSyntax>().Reverse().Select(t => t.Identifier.ValueText + "."))}{known}";
        var shown = given.Count == 0 ? name : $"{name}<{(isOpen ? new string(',', given.Count - 1) : string.Join(", ", arguments.Select(a => a.Name)))}>";
        return new ServiceRef(shown, arguments.Count == 0 ? id : $"{id}<{string.Join(',', arguments.Select(a => a.Id))}>", id, known, found,
            isSure && arguments.TrueForAll(a => a.IsSure), isOpen, arguments.Exists(a => a.HasParameter), arguments);
    }

    private static bool EndsWith(string space, string end) => space == end || space.EndsWith("." + end, StringComparison.Ordinal) || end.StartsWith("global::", StringComparison.Ordinal);

    private static bool UsesParameter(TypeSyntax type) => type.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Any(n => IsParameter(n, n.Identifier.ValueText));

    private static bool IsParameter(SyntaxNode at, string name) => at.Ancestors().Any(a => a switch
    {
        TypeDeclarationSyntax type => Has(type.TypeParameterList, name),
        MethodDeclarationSyntax method => Has(method.TypeParameterList, name),
        LocalFunctionStatementSyntax function => Has(function.TypeParameterList, name),
        _ => false,
    });

    private static bool Has(TypeParameterListSyntax? list, string name) => list?.Parameters.Any(p => p.Identifier.ValueText == name) == true;

    /// <summary>The service a type of the solution is when it is registered as itself.</summary>
    public static ServiceRef Of(SourceType type)
    {
        var count = type.Declarations[0].TypeParameterList?.Parameters.Count ?? 0;
        var known = count == 0 ? type.Name : $"{type.Name}`{count}";
        var id = $"{type.Namespace}.{string.Concat(type.Declarations[0].Ancestors().OfType<TypeDeclarationSyntax>().Reverse().Select(t => t.Identifier.ValueText + "."))}{known}";
        return new ServiceRef(count == 0 ? type.Name : $"{type.Name}<{new string(',', count - 1)}>", id, id, known, type, true, count > 0, false, []);
    }
}

/// <summary>One turn the code takes before it gets to a call: <paramref name="Branch"/> of <paramref name="Total"/> (-1 when they can't cover every case).</summary>
internal sealed record Turn(string Key, int Branch, int Total, string Text);

/// <summary>When a piece of code runs: every way to it, each with the turns on it.</summary>
internal static class Turns
{
    public static readonly IReadOnlyList<Turn> Always = [];

    /// <summary>The turns between a node and the code it is in.</summary>
    public static List<Turn> Of(SyntaxNode node, SyntaxNode body)
    {
        var turns = new List<Turn>();
        for (var child = node; child != body && child.Parent is { } parent; child = parent)
        {
            switch (parent)
            {
                case IfStatementSyntax branch when child == branch.Statement:
                    turns.Add(Branch(branch.Condition, true));
                    break;
                case IfStatementSyntax branch when child == branch.Else:
                    turns.Add(Branch(branch.Condition, false));
                    break;
                case ConditionalExpressionSyntax choice when child == choice.WhenTrue || child == choice.WhenFalse:
                    turns.Add(Branch(choice.Condition, child == choice.WhenTrue));
                    break;
                case SwitchStatementSyntax choice when child is SwitchSectionSyntax section:
                    var isWhole = choice.Sections.Any(s => s.Labels.Any(l => l is DefaultSwitchLabelSyntax));
                    var labels = AuthReader.Flat(string.Join(" ", section.Labels)).TrimEnd(':');
                    turns.Add(new Turn(AuthReader.Flat(choice.Expression.ToString()), choice.Sections.IndexOf(section), isWhole ? choice.Sections.Count : -1, $"{AuthReader.Flat(choice.Expression.ToString())}: {labels}"));
                    break;
                case SwitchExpressionSyntax choice when child is SwitchExpressionArmSyntax arm:
                    turns.Add(new Turn(AuthReader.Flat(choice.GoverningExpression.ToString()), choice.Arms.IndexOf(arm), choice.Arms.Any(a => a.Pattern is DiscardPatternSyntax) ? choice.Arms.Count : -1,
                        $"{AuthReader.Flat(choice.GoverningExpression.ToString())} is {AuthReader.Flat(arm.Pattern.ToString())}"));
                    break;
                case CatchClauseSyntax:
                    turns.Add(new Turn("catch", 0, -1, "an exception is caught"));
                    break;
            }

            // "if (x) return;" before it.
            IEnumerable<SyntaxNode> before = parent switch
            {
                BlockSyntax block => block.Statements.TakeWhile(s => s != child),
                CompilationUnitSyntax unit => unit.Members.TakeWhile(m => m != child).OfType<GlobalStatementSyntax>().Select(g => g.Statement),
                SwitchSectionSyntax section => section.Statements.TakeWhile(s => s != child),
                _ => [],
            };
            turns.AddRange(before.OfType<IfStatementSyntax>().Where(i => i.Else is null && Leaves(i.Statement)).Select(i => Branch(i.Condition, false)));
        }

        return turns;
    }

    private static bool Leaves(StatementSyntax statement) =>
        statement is ReturnStatementSyntax or ThrowStatementSyntax or ContinueStatementSyntax || (statement is BlockSyntax { Statements: [.., var last] } && Leaves(last));

    private static Turn Branch(ExpressionSyntax condition, bool isTrue)
    {
        var bare = condition;
        while (bare is ParenthesizedExpressionSyntax or PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression })
        {
            isTrue ^= bare is PrefixUnaryExpressionSyntax;
            bare = bare is ParenthesizedExpressionSyntax inner ? inner.Expression : ((PrefixUnaryExpressionSyntax)bare).Operand;
        }

        // builder.Environment.IsDevelopment() and env.IsDevelopment() ask the same.
        var text = AuthReader.Flat(bare.ToString());
        var key = bare is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name: var name } } call && name.Identifier.ValueText is "IsDevelopment" or "IsProduction" or "IsStaging" or "IsEnvironment"
            ? name + call.ArgumentList.ToString() : text;
        return new Turn(key, isTrue ? 0 : 1, 2, isTrue ? text : bare is BinaryExpressionSyntax or IsPatternExpressionSyntax ? $"!({text})" : "!" + text);
    }

    public static string Text(IReadOnlyList<Turn> way) => string.Join(" and ", way.Select(t => t.Text).Distinct());

    /// <summary>One of <paramref name="ways"/> is always taken when <paramref name="given"/> was.</summary>
    public static bool Cover(IEnumerable<IReadOnlyList<Turn>> ways, IReadOnlyList<Turn> given) => Cover([.. Under(ways, given)], 0);

    /// <summary>The ways that are still open once <paramref name="given"/> is known.</summary>
    private static IEnumerable<IReadOnlyList<Turn>> Under(IEnumerable<IReadOnlyList<Turn>> ways, IReadOnlyList<Turn> given) => ways
        .Where(w => !w.Any(t => given.Any(g => g.Key == t.Key && g.Branch != t.Branch)))
        .Select(w => (IReadOnlyList<Turn>)[.. w.Where(t => !given.Any(g => g.Key == t.Key))]);

    private static bool Cover(List<IReadOnlyList<Turn>> ways, int depth)
    {
        if (ways.Exists(w => w.Count == 0))
        {
            return true;
        }

        return depth < 8 && ways.SelectMany(w => w).FirstOrDefault(t => t.Total > 0) is { } turn
            && Enumerable.Range(0, turn.Total).All(b => Cover([.. Under(ways, [turn with { Branch = b }])], depth + 1));
    }
}
