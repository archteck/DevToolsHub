using System.Text.RegularExpressions;
using DevToolsHub.Toolbox.Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DevToolsHub.Repos.Core;

// The classes sections are bound to, and what isn't C#: Razor files and texts that name a setting.
internal sealed partial class SettingReader
{
    private static readonly HashSet<string> s_simple = new(StringComparer.Ordinal)
    {
        "String", "Boolean", "Int16", "Int32", "Int64", "Single", "Double", "Decimal", "DateTime", "DateTimeOffset", "DateOnly", "TimeOnly", "TimeSpan", "Guid", "Uri",
        "Version", "CultureInfo", "LogLevel", "HttpStatusCode", "DayOfWeek", "SameSiteMode", "IPAddress",
    };

    private bool IsSimple(TypeSyntax type) => type switch
    {
        NullableTypeSyntax nullable => IsSimple(nullable.ElementType),
        PredefinedTypeSyntax predefined => !predefined.Keyword.IsKind(SyntaxKind.ObjectKeyword),
        ArrayTypeSyntax => false,
        _ => s_simple.Contains(TypeName(type)) || Enums.Contains(TypeName(type)),
    };

    private HashSet<string> Enums => _enums ??= _files.Where(f => f.IsCode).SelectMany(f => EnumPattern.Matches(f.Text)).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);

    [GeneratedRegex(@"\benum\s+@?(\w+)")]
    private static partial Regex EnumPattern { get; }

    private void CollectOptions(SourceFile file)
    {
        foreach (var node in file.Root.DescendantNodes())
        {
            switch (node)
            {
                case GenericNameSyntax { Identifier.ValueText: "IOptions" or "IOptionsSnapshot" or "IOptionsMonitor", TypeArgumentList.Arguments: [var asked] }:
                    if (!_injected.TryGetValue(TypeName(asked), out var places))
                    {
                        _injected[TypeName(asked)] = places = [];
                    }

                    var (path, line) = Place(asked);
                    places.Add((asked, path, line));
                    break;
                case GenericNameSyntax { Identifier.ValueText: "IConfigureOptions" or "IConfigureNamedOptions" or "IPostConfigureOptions", TypeArgumentList.Arguments: [var configured] }:
                    _configuredByClass.Add(TypeName(configured));
                    break;
                case InvocationExpressionSyntax call when CalledName(call)?.Identifier.ValueText is "Configure" or "PostConfigure" or "ConfigureAll" or "PostConfigureAll" or "AddOptions":
                    foreach (var lambda in call.ArgumentList.Arguments.Select(a => a.Expression).OfType<LambdaExpressionSyntax>())
                    {
                        var options = lambda is SimpleLambdaExpressionSyntax simple ? simple.Parameter : (lambda as ParenthesizedLambdaExpressionSyntax)?.ParameterList.Parameters.FirstOrDefault();
                        if (options is null || TypeName(DeclaredType(options)) is not { Length: > 0 } type)
                        {
                            continue;
                        }

                        if (!_setInCode.TryGetValue(type, out var names))
                        {
                            _setInCode[type] = names = new(StringComparer.Ordinal);
                        }

                        names.UnionWith(lambda.DescendantNodes().OfType<AssignmentExpressionSyntax>().Select(a => a.Left).OfType<MemberAccessExpressionSyntax>()
                            .Where(m => m.Expression is IdentifierNameSyntax { Identifier.ValueText: var on } && on == options.Identifier.ValueText).Select(m => m.Name.Identifier.ValueText));
                    }

                    break;
            }
        }
    }

    private void Bind(TypeSyntax? type, ConfigPath path, ExpressionSyntax at, CallFrame? frame)
    {
        if (type is null)
        {
            Cover(path, at, "the code binds the section to an object whose type isn't plain there");
            return;
        }

        _bound.Add(TypeName(type));
        if (!path.IsExact)
        {
            Cover(path, at, $"{TypeName(type)} is bound to a section whose name is only known when the app runs");
        }
        else if (IsSimple(type))
        {
            ReadValue(at, path, frame, type);
        }
        else
        {
            BindTo(type, path, at, false, []);
        }
    }

    /// <param name="optional">The object may be absent, so nothing in it is needed.</param>
    private void BindTo(TypeSyntax type, ConfigPath path, SyntaxNode at, bool optional, IReadOnlyList<SourceType> inside)
    {
        var bare = type is NullableTypeSyntax nullable ? nullable.ElementType : type;
        var lookup = _index.Find(TypeName(bare), bare);
        if (lookup.Type is not { } found || bare is ArrayTypeSyntax)
        {
            Cover(path, at, lookup.IsAmbiguous ? $"it is bound to {TypeName(bare)}, a name more than one class has" : $"it is bound to {bare}, whose properties aren't in this solution");
            return;
        }

        if (inside.Contains(found) || inside.Count > MaxDepth)
        {
            Cover(path, at, $"{found.Name} has itself inside");
            return;
        }

        var types = _index.Bases(found, out _, out var outside).Where(t => t.Declarations[0] is not InterfaceDeclarationSyntax).ToList();
        if (outside.Where(o => !(o.Length > 1 && o[0] == 'I' && char.IsUpper(o[1]))).ToList() is [var other, ..])
        {
            Cover(path, at, $"{found.Name} derives from {other}, which isn't in this solution");
        }

        _followed.Add(path.Path);
        var deeper = inside.Append(found).ToList();
        var constructor = Constructor(found);
        foreach (var parameter in constructor)
        {
            var name = parameter.Identifier.ValueText;
            var (need, reason) = parameter.Default is not null ? (SettingNeed.Optional, "it has a default") : (SettingNeed.Required, "the binder throws without it, as the constructor needs it");
            BindMember(found, name, name, parameter.Type!, need, reason, path, parameter, optional, deeper);
        }

        foreach (var owner in types)
        {
            foreach (var property in owner.Declarations.SelectMany(d => d.Members).OfType<PropertyDeclarationSyntax>())
            {
                if (property.Modifiers.Any(SyntaxKind.StaticKeyword) || !property.Modifiers.Any(SyntaxKind.PublicKeyword) || property.ExpressionBody is not null
                    || constructor.Any(p => p.Identifier.ValueText.Equals(property.Identifier.ValueText, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                var settable = property.AccessorList?.Accessors.Any(a => (a.IsKind(SyntaxKind.SetAccessorDeclaration) || a.IsKind(SyntaxKind.InitAccessorDeclaration)) && a.Modifiers.Count == 0) == true;
                if (!settable && (IsSimple(property.Type) || property.Initializer is null))
                {
                    continue;
                }

                var key = property.AttributeLists.SelectMany(l => l.Attributes).FirstOrDefault(a => SourceIndex.SimpleName(a.Name) is "ConfigurationKeyName" or "ConfigurationKeyNameAttribute")
                    ?.ArgumentList?.Arguments is [var given] ? Text(given.Expression, null) : null;
                var (need, reason) = NeedOf(found, property);
                BindMember(found, property.Identifier.ValueText, key ?? property.Identifier.ValueText, property.Type, need, reason, path, property, optional, deeper);
            }
        }
    }

    private void BindMember(SourceType owner, string name, string key, TypeSyntax type, SettingNeed need, string reason, ConfigPath path, SyntaxNode at, bool optional, IReadOnlyList<SourceType> inside)
    {
        var full = path.Add(new(key, true));
        var place = Place(at is PropertyDeclarationSyntax property ? property.Type : at);
        if (optional)
        {
            (need, reason) = (SettingNeed.Optional, "the object it is in may be absent");
        }

        var bare = type is NullableTypeSyntax nullable ? nullable.ElementType : type;
        var simple = IsSimple(type);
        if (!simple && bare is not ArrayTypeSyntax && _index.Find(TypeName(bare), bare).Type is { } nested && nested.Declarations[0] is not InterfaceDeclarationSyntax)
        {
            BindTo(type, full, at, optional || type is NullableTypeSyntax, inside);
            return;
        }

        // A list, or a type of a package: anything below the key is in it.
        need = simple || need != SettingNeed.Expected ? need : SettingNeed.Unknown;
        _reads.Add(new(full.Path, !simple, need, $"{owner.Name}.{name} ({type}): {(need == SettingNeed.Unknown && !simple ? "it isn't plain if it can be empty" : reason)}", place.File, place.Line));
    }

    /// <summary>The constructor parameters the binder fills: only when there is no constructor without them.</summary>
    private static SeparatedSyntaxList<ParameterSyntax> Constructor(SourceType type)
    {
        var constructors = type.Declarations.SelectMany(d => d.Members).OfType<ConstructorDeclarationSyntax>()
            .Where(c => c.Modifiers.Any(SyntaxKind.PublicKeyword)).Select(c => c.ParameterList.Parameters).ToList();
        constructors.AddRange(type.Declarations.Where(d => d.ParameterList is not null).Select(d => d.ParameterList!.Parameters));
        return constructors is [var only] ? only : default;
    }

    private (SettingNeed Need, string Reason) NeedOf(SourceType type, PropertyDeclarationSyntax property)
    {
        if (_configuredByClass.Contains(type.Name) || (_setInCode.TryGetValue(type.Name, out var names) && names.Contains(property.Identifier.ValueText)))
        {
            return (SettingNeed.Unknown, "the code may set it too");
        }

        if (property.AttributeLists.SelectMany(l => l.Attributes).Any(a => SourceIndex.SimpleName(a.Name) is "Required" or "RequiredAttribute"))
        {
            return (SettingNeed.Required, "marked [Required]");
        }

        return property.Initializer?.Value switch
        {
            null => Silent(property.Type) is { Need: SettingNeed.Expected, Reason: var why } && why.StartsWith("empty", StringComparison.Ordinal)
                ? (SettingNeed.Expected, "null without a value") : Silent(property.Type),
            // = "" and = null! only keep the compiler quiet.
            var value when property.Type is not NullableTypeSyntax && IsEmpty(value) => (SettingNeed.Expected, "empty without a value"),
            _ => (SettingNeed.Optional, "it has a default"),
        };
    }

    private static bool IsEmpty(ExpressionSyntax value) => value switch
    {
        PostfixUnaryExpressionSyntax bang => IsEmpty(bang.Operand),
        LiteralExpressionSyntax literal => literal.IsKind(SyntaxKind.NullLiteralExpression) || literal.IsKind(SyntaxKind.DefaultLiteralExpression)
                                           || (literal.IsKind(SyntaxKind.StringLiteralExpression) && literal.Token.ValueText.Length == 0),
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Empty", Expression: PredefinedTypeSyntax or IdentifierNameSyntax { Identifier.ValueText: "String" } } => true,
        _ => false,
    };

    // ------------------------------------------------------------ Razor and texts

    [GeneratedRegex(@"(?:@inject\s+|\[Inject\][^;{]*?\s)(?:[\w.]+\.)?IConfiguration\s+(\w+)")]
    private static partial Regex InjectPattern { get; }

    [GeneratedRegex("""\b(?<on>\w+)\s*(?:\.\s*(?<call>GetValue\s*<[^>]+>+|GetConnectionString|GetSection|GetRequiredSection|GetChildren)\s*\(|(?<call>\[))\s*(?:@?"(?<key>[^"\r\n]*)"\s*(?<end>[\])+,]))?""")]
    private static partial Regex RazorReadPattern { get; }

    private HashSet<string>? _razorNames;

    private void ReadRazor(SourceFile file)
    {
        // An @inject in _Imports.razor or _ViewImports.cshtml is seen in the other files.
        _razorNames ??= _files.Where(f => !f.IsCode).SelectMany(f => InjectPattern.Matches(f.Text)).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        if (_razorNames.Count == 0)
        {
            return;
        }

        foreach (Match match in RazorReadPattern.Matches(file.Text))
        {
            if (!_razorNames.Contains(match.Groups["on"].Value))
            {
                continue;
            }

            var line = file.Text.AsSpan(0, match.Index).Count('\n') + 1;
            var call = match.Groups["call"].Value;
            if (!match.Groups["key"].Success || match.Groups["end"].Value == "+" || match.Groups["key"].Value.Length == 0)
            {
                _dynamic.Add(new(string.Empty, true, SettingNeed.Unknown, $"{file.Name}:{line} reads a setting whose name is only known when the app runs.", file.Path, line));
                continue;
            }

            var key = (call == "GetConnectionString" ? "ConnectionStrings:" : string.Empty) + match.Groups["key"].Value;
            _reads.Add(new(key, call.EndsWith("Section", StringComparison.Ordinal), SettingNeed.Unknown, "A Razor file reads it", file.Path, line));
        }
    }

    private void ReadLiteral(SourceFile file, Match match, HashSet<string> literals)
    {
        var text = match.Groups[1].Value;
        if (file.IsCode && text.StartsWith("Name=", StringComparison.OrdinalIgnoreCase) && text.Length > 5 && !text.Contains(';', StringComparison.Ordinal)
            && file.Root.FindToken(match.Index).IsKind(SyntaxKind.StringLiteralToken))
        {
            // UseSqlServer("Name=Books"): EF Core looks for the connection string with that name.
            var name = text[5..].Trim();
            var line = file.Text.AsSpan(0, match.Index).Count('\n') + 1;
            _reads.Add(new(name.Contains(':', StringComparison.Ordinal) ? name : "ConnectionStrings:" + name, false, SettingNeed.Expected, "A connection string by its name (Name=)", file.Path, line));
        }

        text = text.Trim('%').Replace("__", ":", StringComparison.Ordinal);
        literals.Add(text);
        if (text.Contains('{', StringComparison.Ordinal))
        {
            literals.Add(text[(text.LastIndexOf(':') + 1)..]);
        }
    }
}
