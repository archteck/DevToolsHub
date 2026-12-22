using System.Text.RegularExpressions;
using DevToolsHub.Toolbox.Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DevToolsHub.Repos.Core;

// What an expression is: the section a variable holds, the text of a key, the calls a parameter gets its value from.
internal sealed partial class SettingReader
{
    private static readonly ConfigPath s_root = new(string.Empty, true);
    private static readonly ConfigPath s_unknown = new(string.Empty, false);

    /// <summary>The section an expression stands for, or null when it isn't configuration.</summary>
    private ConfigPath? Config(ExpressionSyntax expression, CallFrame? frame, int depth = 0)
    {
        if (depth > MaxDepth)
        {
            return null;
        }

        switch (expression)
        {
            case ParenthesizedExpressionSyntax inner:
                return Config(inner.Expression, frame, depth + 1);
            case PostfixUnaryExpressionSyntax bang when bang.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                return Config(bang.Operand, frame, depth + 1);
            case CastExpressionSyntax cast:
                return Config(cast.Expression, frame, depth + 1);
            case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.CoalesceExpression) || binary.IsKind(SyntaxKind.AsExpression):
                return Config(binary.Left, frame, depth + 1);
            case InvocationExpressionSyntax call:
                return ConfigOfCall(call, frame, depth);
            case MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax or BaseExpressionSyntax } own:
                return own.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault() is { } type ? ConfigOfMember(type, own.Name.Identifier.ValueText, depth) : null;
            case MemberAccessExpressionSyntax access:
                if (access.Expression is IdentifierNameSyntax { Identifier.ValueText: var owner } && Find(owner, access) is null
                    && _index.Find(owner, access).Type is { } holder)
                {
                    return ConfigOfMember(holder.Declarations[0], access.Name.Identifier.ValueText, depth);
                }

                // builder.Configuration, context.Configuration; not ReadFrom.Configuration(...) or a namespace.
                return access.Name.Identifier.ValueText == "Configuration" && access.Parent is not InvocationExpressionSyntax && !IsOtherConfiguration(access)
                       && !access.Expression.ToString().EndsWith("Microsoft.Extensions", StringComparison.Ordinal) ? s_root : null;
            case IdentifierNameSyntax name:
                return Find(name.Identifier.ValueText, name) switch
                {
                    ParameterSyntax parameter => ConfigOfParameter(parameter, frame, depth),
                    VariableDeclaratorSyntax { Parent.Parent: LocalDeclarationStatementSyntax } local => ConfigOfLocal(local, frame, depth),
                    { } member when member.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault() is { } declaring => ConfigOfMember(declaring, name.Identifier.ValueText, depth),
                    _ => null,
                };
            default:
                return null;
        }
    }

    private ConfigPath? ConfigOfCall(InvocationExpressionSyntax call, CallFrame? frame, int depth)
    {
        var method = CalledName(call);
        var name = method?.Identifier.ValueText ?? string.Empty;
        switch (name)
        {
            case "GetSection" or "GetRequiredSection" when call is { Expression: MemberAccessExpressionSyntax access, ArgumentList.Arguments: [var key] }:
                return Config(access.Expression, frame, depth + 1) is { } parent ? parent.Add(Key(key.Expression, frame, depth)) : null;
            case "GetRequiredService" or "GetService" when method is GenericNameSyntax generic:
                return IsConfigType(generic.TypeArgumentList.Arguments[0]) ? s_root : null;
            case "Build" when call.Expression is MemberAccessExpressionSyntax builder:
                return IsConfigurationBuilder(builder.Expression, 0) ? s_root : null;
        }

        // A method of the solution that returns a section.
        if (SectionMethods.Contains(name) && Methods(name) is [MethodDeclarationSyntax only] && IsConfigType(only.ReturnType)
            && FrameOf(only, call, frame) is { } inside)
        {
            var returned = only.ExpressionBody?.Expression ?? only.Body?.DescendantNodes().OfType<ReturnStatementSyntax>().Select(r => r.Expression).FirstOrDefault();
            return (returned is null ? null : Config(returned, inside, depth + 1)) ?? s_unknown;
        }

        return null;
    }

    [GeneratedRegex(@"\bI?Configuration\w*\??\s+(\w+)\s*[(<]")]
    private static partial Regex SectionMethodPattern { get; }

    [GeneratedRegex("(?:builder|context|ctx|host|app)$", RegexOptions.IgnoreCase)]
    private static partial Regex HostPattern { get; }

    private HashSet<string>? _sectionMethods;
    private bool? _hasOtherConfiguration;

    /// <summary>The names of the methods that seem to return a section: only those are looked for.</summary>
    private HashSet<string> SectionMethods => _sectionMethods ??=
        _files.Where(f => f.IsCode).SelectMany(f => SectionMethodPattern.Matches(f.Text)).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);

    /// <summary>A property called Configuration in a class of the solution that has nothing to do with settings (Debug or Release, say).</summary>
    private bool IsOtherConfiguration(MemberAccessExpressionSyntax access)
    {
        _hasOtherConfiguration ??= Named("property Configuration", "Configuration", n => n is PropertyDeclarationSyntax { Identifier.ValueText: "Configuration" } p && !IsConfigType(p.Type)
            || n is ParameterSyntax { Identifier.ValueText: "Configuration", Type: { } type } && !IsConfigType(type)).Count > 0;
        if (_hasOtherConfiguration == false)
        {
            return false;
        }

        return TypeOf(access.Expression) is { } declared && _index.Find(TypeName(declared), declared).Type is { } owner && Member(owner.Declarations[0], "Configuration") is { } member
            ? !IsConfigType(DeclaredType(member.Member)) : !HostPattern.IsMatch(SourceIndex.SimpleName(access.Expression));
    }

    private bool IsConfigurationBuilder(ExpressionSyntax expression, int depth) => depth < 40 && expression switch
    {
        ObjectCreationExpressionSyntax { Type: var type } => TypeName(type) == "ConfigurationBuilder",
        InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } => IsConfigurationBuilder(access.Expression, depth + 1),
        IdentifierNameSyntax name => Find(name.Identifier.ValueText, name) is VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax declaration } variable
                                     && (TypeName(declaration.Type) is "ConfigurationBuilder" or "IConfigurationBuilder"
                                         || (variable.Initializer is { } value && IsConfigurationBuilder(value.Value, depth + 1))),
        _ => false,
    };

    private ConfigPath? ConfigOfLocal(VariableDeclaratorSyntax local, CallFrame? frame, int depth)
    {
        if (local.Initializer is { Value: not LiteralExpressionSyntax } initializer)
        {
            return Config(initializer.Value, frame, depth + 1);
        }

        if (!IsConfigType(((VariableDeclarationSyntax)local.Parent!).Type))
        {
            return null;
        }

        var scope = local.Ancestors().First(a => a is BlockSyntax or CompilationUnitSyntax or SwitchSectionSyntax);
        return Same(Assigned(scope, local.Identifier.ValueText).Select(v => Config(v, frame, depth + 1) ?? s_unknown)) ?? s_unknown;
    }

    private ConfigPath? ConfigOfParameter(ParameterSyntax parameter, CallFrame? frame, int depth)
    {
        var owner = Owner(parameter);
        if (owner is AnonymousFunctionExpressionSyntax lambda)
        {
            // AddOptions<T>().Configure<IConfiguration>((options, configuration) => ...)
            var type = parameter.Type;
            if (type is null && Outer(lambda).Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call }
                && CalledName(call) is GenericNameSyntax { Identifier.ValueText: "Configure" or "PostConfigure" or "Validate", TypeArgumentList.Arguments: var types }
                && lambda is ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters: var all } && all.IndexOf(parameter) is var at and > 0 && at <= types.Count)
            {
                type = types[at - 1];
            }

            return IsConfigType(type) ? Unbound(type) : null;
        }

        if (owner is TypeDeclarationSyntax type0)
        {
            return ConfigOfMember(type0, parameter.Identifier.ValueText, depth);
        }

        for (var f = frame; f is not null; f = f.Parent)
        {
            if (f.Method == owner)
            {
                return f.Arguments.TryGetValue(parameter.Identifier.ValueText, out var argument) ? Config(argument, f.Parent, depth + 1) : IsConfigType(parameter.Type) ? s_unknown : null;
            }
        }

        return IsConfigType(parameter.Type) ? Unbound(parameter.Type) : null;
    }

    /// <summary>What dependency injection gives: the whole configuration; a section could be any.</summary>
    private static ConfigPath Unbound(TypeSyntax? type) => TypeName(type) is "IConfigurationSection" or "ConfigurationSection" ? s_unknown : s_root;

    private ConfigPath? ConfigOfMember(TypeDeclarationSyntax usedIn, string name, int depth)
    {
        if (depth > MaxDepth || Member(usedIn, name) is not { } found)
        {
            return null;
        }

        var (member, type) = found;
        switch (member)
        {
            case ParameterSyntax parameter when IsConfigType(parameter.Type):
                var values = Frames(type, null, 0).Where(f => f is not null && f.Arguments.ContainsKey(name)).Select(f => Config(f!.Arguments[name], f.Parent, depth + 1) ?? s_unknown);
                return Same(values) ?? Unbound(parameter.Type);
            case PropertyDeclarationSyntax property when IsConfigType(property.Type):
                var body = property.ExpressionBody?.Expression ?? property.Initializer?.Value
                    ?? property.AccessorList?.Accessors.Where(a => a.IsKind(SyntaxKind.GetAccessorDeclaration)).Select(a => a.ExpressionBody?.Expression).FirstOrDefault();
                return body is not null && !IsEmpty(body) ? Config(body, null, depth + 1) ?? s_unknown : ConfigAssigned(usedIn, name, property.Type, depth);
            case VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax { Type: var declared } } field when IsConfigType(declared):
                return field.Initializer is { } value && !IsEmpty(value.Value)
                    ? Config(value.Value, null, depth + 1) ?? s_unknown : ConfigAssigned(usedIn, name, declared, depth);
            default:
                return null;
        }
    }

    private ConfigPath ConfigAssigned(TypeDeclarationSyntax usedIn, string name, TypeSyntax declared, int depth)
    {
        var values = new List<ConfigPath>();
        foreach (var declaration in Declarations(usedIn))
        {
            foreach (var value in Assigned(declaration, name))
            {
                foreach (var frame in Frames(value, null, 0))
                {
                    values.Add(Config(value, frame, depth + 1) ?? s_unknown);
                }
            }
        }

        return Same(values) ?? Unbound(declared);
    }

    /// <summary>The one value they all are, unknown when they differ, null when there are none.</summary>
    private static ConfigPath? Same(IEnumerable<ConfigPath> values)
    {
        var distinct = values.Distinct().Take(2).ToList();
        return distinct.Count switch { 0 => null, 1 => distinct[0], _ => s_unknown };
    }

    private static IEnumerable<ExpressionSyntax> Assigned(SyntaxNode scope, string name) =>
        scope.DescendantNodes().OfType<AssignmentExpressionSyntax>()
            .Where(a => a.IsKind(SyntaxKind.SimpleAssignmentExpression) && a.Left is IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax }
                        && SourceIndex.SimpleName(a.Left) == name && a.Parent is not InitializerExpressionSyntax)
            .Select(a => a.Right);

    // ------------------------------------------------------------ keys

    /// <summary>The key an expression has; when it isn't known in full, the sections it surely starts with.</summary>
    private ConfigPath Key(ExpressionSyntax expression, CallFrame? frame, int depth = 0)
    {
        if (Text(expression, frame, depth) is { } text)
        {
            return new(text.Trim(':'), true);
        }

        var start = Start(expression, frame, depth);
        var end = start.LastIndexOf(':');
        return new(end < 0 ? string.Empty : start[..end], false);
    }

    private string Start(ExpressionSyntax expression, CallFrame? frame, int depth)
    {
        switch (expression)
        {
            case BinaryExpressionSyntax sum when sum.IsKind(SyntaxKind.AddExpression):
                return Text(sum.Left, frame, depth) is { } left ? left + Start(sum.Right, frame, depth) : Start(sum.Left, frame, depth);
            case InterpolatedStringExpressionSyntax interpolated:
                var start = string.Empty;
                foreach (var part in interpolated.Contents)
                {
                    var text = part is InterpolatedStringTextSyntax plain ? plain.TextToken.ValueText : Text(((InterpolationSyntax)part).Expression, frame, depth);
                    if (text is null)
                    {
                        break;
                    }

                    start += text;
                }

                return start;
            default:
                return string.Empty;
        }
    }

    private string? Text(ExpressionSyntax expression, CallFrame? frame, int depth = 0)
    {
        if (depth > MaxDepth)
        {
            return null;
        }

        if (_index.Text(expression, name => Variable(name, expression, frame, depth)) is { } text)
        {
            return text;
        }

        // public static string SectionName => "Books";
        var (type, member) = expression switch
        {
            MemberAccessExpressionSyntax access => (_index.Find(SourceIndex.SimpleName(access.Expression), access).Type?.Declarations[0], access.Name.Identifier.ValueText),
            IdentifierNameSyntax name => (name.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault(), name.Identifier.ValueText),
            _ => (null, string.Empty),
        };
        return type is not null && Member(type, member) is { Member: PropertyDeclarationSyntax property } && property.Modifiers.Any(SyntaxKind.StaticKeyword)
               && (property.ExpressionBody?.Expression ?? (property.AccessorList?.Accessors is [var only] && only.IsKind(SyntaxKind.GetAccessorDeclaration)
                   ? property.Initializer?.Value ?? only.ExpressionBody?.Expression : null)) is { } value
            ? Text(value, null, depth + 1) : null;
    }

    private string? Variable(string name, ExpressionSyntax usedAt, CallFrame? frame, int depth)
    {
        switch (Find(name, usedAt))
        {
            case ParameterSyntax parameter:
                var owner = Owner(parameter);
                for (var f = frame; f is not null; f = f.Parent)
                {
                    if (f.Method == owner)
                    {
                        return f.Arguments.TryGetValue(name, out var argument) ? Text(argument, f.Parent, depth + 1)
                            : parameter.Default is { } byDefault ? Text(byDefault.Value, null, depth + 1) : null;
                    }
                }

                return null;
            case VariableDeclaratorSyntax { Parent.Parent: LocalDeclarationStatementSyntax, Initializer: { } initializer } local
                when !Assigned(local.Ancestors().First(a => a is BlockSyntax or CompilationUnitSyntax or SwitchSectionSyntax), name).Any():
                return Text(initializer.Value, frame, depth + 1);
            default:
                return null;
        }
    }

    // ------------------------------------------------------------ names

    /// <summary>What a name is where it is used: a parameter, a local variable, or a member of the type.</summary>
    private SyntaxNode? Find(string name, SyntaxNode usedAt)
    {
        foreach (var scope in usedAt.Ancestors())
        {
            var parameters = scope switch
            {
                SimpleLambdaExpressionSyntax simple => [simple.Parameter],
                TypeDeclarationSyntax => [],
                _ => Parameters(scope),
            };
            if (parameters.FirstOrDefault(p => p.Identifier.ValueText == name) is { } parameter)
            {
                return parameter;
            }

            var statements = scope switch
            {
                BlockSyntax block => block.Statements,
                SwitchSectionSyntax section => section.Statements,
                CompilationUnitSyntax unit => unit.Members.OfType<GlobalStatementSyntax>().Select(g => g.Statement),
                _ => Enumerable.Empty<StatementSyntax>(),
            };
            if (statements.OfType<LocalDeclarationStatementSyntax>().SelectMany(l => l.Declaration.Variables).FirstOrDefault(v => v.Identifier.ValueText == name) is { } local)
            {
                return local;
            }

            if (scope is TypeDeclarationSyntax type && Member(type, name) is { } member)
            {
                return member.Member;
            }
        }

        return null;
    }

    private IEnumerable<TypeDeclarationSyntax> Declarations(TypeDeclarationSyntax type)
    {
        var known = _index.All(type.Identifier.ValueText).FirstOrDefault(t => t.Declarations.Contains(type));
        return known is null ? [type] : _index.Bases(known, out _, out _).SelectMany(b => b.Declarations);
    }

    /// <summary>A field, property or primary constructor parameter, also of a base class.</summary>
    private (SyntaxNode Member, TypeDeclarationSyntax Type)? Member(TypeDeclarationSyntax type, string name)
    {
        foreach (var declaration in Declarations(type))
        {
            if (declaration.ParameterList?.Parameters.FirstOrDefault(p => p.Identifier.ValueText == name) is { } parameter)
            {
                return (parameter, declaration);
            }

            foreach (var member in declaration.Members)
            {
                if (member is PropertyDeclarationSyntax property && property.Identifier.ValueText == name)
                {
                    return (property, declaration);
                }

                if (member is FieldDeclarationSyntax field && field.Declaration.Variables.FirstOrDefault(v => v.Identifier.ValueText == name) is { } variable)
                {
                    return (variable, declaration);
                }
            }
        }

        return null;
    }

    private static SyntaxNode? Owner(ParameterSyntax parameter) => parameter.Parent is ParameterListSyntax list ? list.Parent : parameter.Parent;

    private static SeparatedSyntaxList<ParameterSyntax> Parameters(SyntaxNode method) => method switch
    {
        BaseMethodDeclarationSyntax m => m.ParameterList.Parameters,
        LocalFunctionStatementSyntax f => f.ParameterList.Parameters,
        ParenthesizedLambdaExpressionSyntax l => l.ParameterList.Parameters,
        TypeDeclarationSyntax { ParameterList: { } primary } => primary.Parameters,
        _ => default,
    };

    private static SimpleNameSyntax? CalledName(InvocationExpressionSyntax call) => call.Expression switch
    {
        MemberAccessExpressionSyntax access => access.Name,
        MemberBindingExpressionSyntax binding => binding.Name,
        SimpleNameSyntax name => name,
        _ => null,
    };

    /// <summary>The expression with the parentheses, casts and ! around it.</summary>
    private static ExpressionSyntax Outer(ExpressionSyntax expression)
    {
        while (expression.Parent is ParenthesizedExpressionSyntax or CastExpressionSyntax
               || (expression.Parent is PostfixUnaryExpressionSyntax && expression.Parent.IsKind(SyntaxKind.SuppressNullableWarningExpression)))
        {
            expression = (ExpressionSyntax)expression.Parent;
        }

        return expression;
    }

    private static string TypeName(TypeSyntax? type) => type is null ? string.Empty : SourceIndex.SimpleName(type);

    private static bool IsConfigType(TypeSyntax? type) => s_configTypes.Contains(TypeName(type));

    private static bool ReturnsConfig(SyntaxNode returned) =>
        returned.Ancestors().FirstOrDefault(a => a is MethodDeclarationSyntax or LocalFunctionStatementSyntax or PropertyDeclarationSyntax or AnonymousFunctionExpressionSyntax) switch
        {
            MethodDeclarationSyntax m => IsConfigType(m.ReturnType),
            LocalFunctionStatementSyntax f => IsConfigType(f.ReturnType),
            PropertyDeclarationSyntax p => IsConfigType(p.Type),
            _ => false,
        };

    // ------------------------------------------------------------ calls

    /// <summary>The methods and local functions of the solution with a name.</summary>
    private List<SyntaxNode> Methods(string name) => Named("method " + name, name, n => n switch
    {
        MethodDeclarationSyntax m => m.Identifier.ValueText == name,
        LocalFunctionStatementSyntax f => f.Identifier.ValueText == name,
        _ => false,
    });

    private List<SyntaxNode> Named(string key, string name, Func<SyntaxNode, bool> fits)
    {
        if (!_calls.TryGetValue(key, out var found))
        {
            _calls[key] = found = name.Length == 0 ? [] : [.. _files.Where(f => f.IsCode && f.Text.Contains(name, StringComparison.Ordinal)).SelectMany(f => f.Root.DescendantNodes()).Where(fits)];
        }

        return found;
    }

    /// <summary>
    /// The ways the code around an expression is called, when what it says depends on a parameter. A single null when it
    /// doesn't, or when no call was found.
    /// </summary>
    private List<CallFrame?> Frames(ExpressionSyntax expression)
    {
        var method = expression.Ancestors().FirstOrDefault(a => a is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or TypeDeclarationSyntax);
        return method is null or TypeDeclarationSyntax ? [null] : Frames(expression, method, 0);
    }

    private List<CallFrame?> Frames(SyntaxNode at, SyntaxNode? method, int depth)
    {
        method ??= at is TypeDeclarationSyntax ? at : at.Ancestors().FirstOrDefault(a => a is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or TypeDeclarationSyntax);
        if (method is null || depth > 5 || (method is TypeDeclarationSyntax && method != at) || (method != at && !DependsOnCaller(at, method)))
        {
            return [null];
        }

        var name = method switch
        {
            MethodDeclarationSyntax m => m.Identifier.ValueText,
            LocalFunctionStatementSyntax f => f.Identifier.ValueText,
            ConstructorDeclarationSyntax c => c.Identifier.ValueText,
            TypeDeclarationSyntax t => t.Identifier.ValueText,
            _ => string.Empty,
        };
        var calls = method is ConstructorDeclarationSyntax or TypeDeclarationSyntax
            ? Named("new " + name, name, n => n is ObjectCreationExpressionSyntax { ArgumentList: not null } o && TypeName(o.Type) == name)
            : Named("call " + name, name, n => n is InvocationExpressionSyntax i && CalledName(i)?.Identifier.ValueText == name);
        var frames = new List<CallFrame?>();
        foreach (var call in calls)
        {
            // A method that calls itself says nothing new.
            if (FrameOf(method, call, null) is not { } frame || call.Ancestors().Contains(method))
            {
                continue;
            }

            foreach (var parent in Frames(call, null, depth + 1))
            {
                frames.Add(frame with { Parent = parent });
            }

            if (frames.Count >= MaxFrames)
            {
                _notices.Add($"{name}() is called from too many places to follow them all.");
                _dynamic.Add(new(string.Empty, true, SettingNeed.Unknown, $"{name}() reads settings and is called from too many places to follow.", Place(method).File, Place(method).Line));
                break;
            }
        }

        return frames.Count == 0 ? [null] : frames;
    }

    /// <summary>The statement uses a parameter that can hold a key, a section or a type, itself or through a variable.</summary>
    private static bool DependsOnCaller(SyntaxNode at, SyntaxNode method)
    {
        var names = Parameters(method).Where(p => IsConfigType(p.Type) || TypeName(p.Type) is "string" or "String").Select(p => p.Identifier.ValueText)
            .Concat((method switch
            {
                MethodDeclarationSyntax m => m.TypeParameterList,
                LocalFunctionStatementSyntax f => f.TypeParameterList,
                _ => null,
            })?.Parameters.Select(p => p.Identifier.ValueText) ?? []).ToHashSet(StringComparer.Ordinal);
        if (names.Count == 0)
        {
            return false;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<SyntaxNode>([at.AncestorsAndSelf().TakeWhile(a => a != method).FirstOrDefault(a => a is (StatementSyntax and not BlockSyntax) or ArrowExpressionClauseSyntax) ?? at]);
        while (pending.TryPop(out var node))
        {
            foreach (var used in node.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Select(i => i.Identifier.ValueText).Where(seen.Add))
            {
                if (names.Contains(used))
                {
                    return true;
                }

                foreach (var variable in method.DescendantNodes().OfType<VariableDeclaratorSyntax>().Where(v => v.Identifier.ValueText == used && v.Initializer is not null))
                {
                    pending.Push(variable.Initializer!);
                }
            }
        }

        return false;
    }

    /// <summary>The arguments of a call by parameter, or null when it can't be a call to that method.</summary>
    private CallFrame? FrameOf(SyntaxNode method, SyntaxNode call, CallFrame? parent)
    {
        var parameters = Parameters(method);
        var arguments = (call switch
        {
            InvocationExpressionSyntax i => i.ArgumentList,
            BaseObjectCreationExpressionSyntax o => o.ArgumentList,
            _ => null,
        })?.Arguments.ToList() ?? [];
        var values = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
        var at = 0;
        var sure = true;
        if (call is InvocationExpressionSyntax invocation)
        {
            var receiver = (invocation.Expression as MemberAccessExpressionSyntax)?.Expression;
            var type = method.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
            var isStatic = method is MethodDeclarationSyntax m && m.Modifiers.Any(SyntaxKind.StaticKeyword);
            if (method is LocalFunctionStatementSyntax)
            {
                if (receiver is not null || !call.Ancestors().Contains(method.Parent is GlobalStatementSyntax ? method.Parent.Parent : method.Parent))
                {
                    return null;
                }
            }
            else if (receiver is null or ThisExpressionSyntax or BaseExpressionSyntax)
            {
                if (type is null || call.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault() is not { } from
                    || (!from.Ancestors().Contains(type) && !Declarations(from).Contains(type)))
                {
                    return null;
                }
            }
            else if (parameters is [{ } first, ..] && first.Modifiers.Any(SyntaxKind.ThisKeyword) && SourceIndex.SimpleName(receiver) != type?.Identifier.ValueText)
            {
                values[first.Identifier.ValueText] = receiver;
                at = 1;
            }
            else if (isStatic)
            {
                if (SourceIndex.SimpleName(receiver) != type?.Identifier.ValueText)
                {
                    return null;
                }
            }
            else
            {
                // An object: its declared type is the class, or something the class derives from.
                var name = TypeName(TypeOf(receiver));
                sure = type is not null && (name == type.Identifier.ValueText || Declarations(type).Any(d => d.Identifier.ValueText == name));
                if (!sure && name.Length > 0 && name != "var" && _index.All(name).Count == 0)
                {
                    return null;
                }
            }
        }

        foreach (var argument in arguments)
        {
            var parameter = argument.NameColon is { } named ? parameters.FirstOrDefault(p => p.Identifier.ValueText == named.Name.Identifier.ValueText)
                : at < parameters.Count ? parameters[at++] : parameters.Count > 0 && parameters[^1].Modifiers.Any(SyntaxKind.ParamsKeyword) ? parameters[^1] : null;
            if (parameter is null)
            {
                return null;
            }

            values.TryAdd(parameter.Identifier.ValueText, argument.Expression);
        }

        return parameters.All(p => values.ContainsKey(p.Identifier.ValueText) || p.Default is not null || p.Modifiers.Any(SyntaxKind.ParamsKeyword))
            ? new CallFrame(method, call, values, parent, sure) : null;
    }

    // ------------------------------------------------------------ types

    /// <summary>The type a type parameter has in this call, or the type itself.</summary>
    private static TypeSyntax Resolve(TypeSyntax type, CallFrame? frame)
    {
        for (var f = frame; f is not null; f = f.Parent)
        {
            var parameters = (f.Method switch
            {
                MethodDeclarationSyntax m => m.TypeParameterList,
                LocalFunctionStatementSyntax l => l.TypeParameterList,
                _ => null,
            })?.Parameters;
            var at = parameters?.IndexOf(p => p.Identifier.ValueText == TypeName(type)) ?? -1;
            if (at >= 0 && f.Call is InvocationExpressionSyntax call && CalledName(call) is GenericNameSyntax generic && at < generic.TypeArgumentList.Arguments.Count)
            {
                type = generic.TypeArgumentList.Arguments[at];
            }
        }

        return type;
    }

    /// <summary>The type an object is declared with, or made with; null when it isn't plain.</summary>
    private TypeSyntax? TypeOf(ExpressionSyntax expression)
    {
        switch (expression)
        {
            case ObjectCreationExpressionSyntax created:
                return created.Type;
            case ParenthesizedExpressionSyntax inner:
                return TypeOf(inner.Expression);
            case MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } own when own.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault() is { } type:
                return DeclaredType(Member(type, own.Name.Identifier.ValueText)?.Member);
            case IdentifierNameSyntax name:
                return DeclaredType(Find(name.Identifier.ValueText, name));
            default:
                return null;
        }
    }

    private TypeSyntax? DeclaredType(SyntaxNode? declaration)
    {
        switch (declaration)
        {
            case PropertyDeclarationSyntax property:
                return property.Type;
            case VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax { Type: var type } } variable:
                return type.IsVar ? variable.Initializer is { } value ? TypeOf(value.Value) : null : type;
            case ParameterSyntax { Type: { } declared }:
                return declared;
            case ParameterSyntax parameter when Owner(parameter) is AnonymousFunctionExpressionSyntax lambda
                                                && Outer(lambda).Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call }
                                                && CalledName(call) is { Identifier.ValueText: "Configure" or "PostConfigure" or "ConfigureAll" or "PostConfigureAll" or "AddOptions" } method:
                // Configure<T>(options => ...), or AddOptions<T>().Configure(options => ...).
                var first = lambda is SimpleLambdaExpressionSyntax || (lambda is ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters: [var p, ..] } && p == parameter);
                return !first ? null : BuilderType(call.Expression is MemberAccessExpressionSyntax access ? access.Expression : call, null)
                                       ?? (method as GenericNameSyntax)?.TypeArgumentList.Arguments[0];
            default:
                return null;
        }
    }

    /// <summary>The T of the AddOptions&lt;T&gt;() a chain of calls starts with.</summary>
    private TypeSyntax? BuilderType(ExpressionSyntax expression, CallFrame? frame)
    {
        for (var depth = 0; depth < 40; depth++)
        {
            switch (expression)
            {
                case InvocationExpressionSyntax call when CalledName(call) is GenericNameSyntax { Identifier.ValueText: "AddOptions" or "AddOptionsWithValidateOnStart" } generic:
                    return Resolve(generic.TypeArgumentList.Arguments[0], frame);
                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access }:
                    expression = access.Expression;
                    break;
                case IdentifierNameSyntax name when Find(name.Identifier.ValueText, name) is VariableDeclaratorSyntax { Initializer: { } value }:
                    expression = value.Value;
                    break;
                case IdentifierNameSyntax name when Find(name.Identifier.ValueText, name) is ParameterSyntax { Type: GenericNameSyntax { Identifier.ValueText: "OptionsBuilder" } builder }:
                    return Resolve(builder.TypeArgumentList.Arguments[0], frame);
                default:
                    return null;
            }
        }

        return null;
    }
}
