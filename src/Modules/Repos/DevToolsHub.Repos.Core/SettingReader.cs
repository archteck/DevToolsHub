using DevToolsHub.Toolbox.Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DevToolsHub.Repos.Core;

/// <summary>A configuration object in the code: the section it stands for.</summary>
/// <param name="Path">Empty for the whole configuration.</param>
/// <param name="IsExact">False when the section is somewhere under <paramref name="Path"/>, and the code doesn't say where.</param>
internal readonly record struct ConfigPath(string Path, bool IsExact)
{
    public ConfigPath Add(ConfigPath key) =>
        !IsExact ? this : new(Path.Length == 0 ? key.Path : key.Path.Length == 0 ? Path : Path + ":" + key.Path, key.IsExact);
}

/// <summary>A method and one of the calls to it, so its parameters have values; <paramref name="Parent"/> is the caller's own.</summary>
/// <param name="IsSure">False when the call may be to another method of the same name.</param>
internal sealed record CallFrame(SyntaxNode Method, SyntaxNode? Call, IReadOnlyDictionary<string, ExpressionSyntax> Arguments, CallFrame? Parent, bool IsSure);

/// <summary>
/// Finds where a project reads its configuration. Nothing runs: a section or a key is followed through variables,
/// fields and the parameters of the project's own methods while it is plain to see, and noted as unknown otherwise.
/// </summary>
internal sealed partial class SettingReader(IReadOnlyList<EndpointProject> projects, CancellationToken cancellationToken)
{
    private const int MaxDepth = 12;
    private const int MaxFrames = 200;

    private static readonly HashSet<string> s_configTypes = new(StringComparer.Ordinal)
    {
        "IConfiguration", "IConfigurationRoot", "IConfigurationManager", "ConfigurationManager", "ConfigurationRoot", "IConfigurationSection", "ConfigurationSection",
    };

    // They get the configuration to keep or to check it, not to read settings from it.
    private static readonly HashSet<string> s_neutral = new(StringComparer.Ordinal)
    {
        "AddSingleton", "TryAddSingleton", "AddScoped", "AddTransient", "AddConfiguration", "ThrowIfNull", "Equals", "ReferenceEquals", "nameof", "OnChange", "NotNull", "UseConfiguration",
    };

    // They read one section of the configuration they get, unless another name is given.
    private static readonly Dictionary<string, string> s_sectionReaders = new(StringComparer.Ordinal)
    {
        ["AddMicrosoftIdentityWebApi"] = "AzureAd", ["AddMicrosoftIdentityWebApp"] = "AzureAd", ["AddMicrosoftIdentityWebApiAuthentication"] = "AzureAd",
        ["AddMicrosoftIdentityWebAppAuthentication"] = "AzureAd", ["AddFeatureManagement"] = "FeatureManagement",
    };

    private readonly SourceIndex _index = new(projects);
    private readonly HashSet<SettingRead> _reads = [];
    private readonly HashSet<SettingRead> _dynamic = [];
    private readonly HashSet<string> _followed = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _notices = new(StringComparer.Ordinal);
    private readonly HashSet<string> _bound = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<(TypeSyntax Type, string File, int Line)>> _injected = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _setInCode = new(StringComparer.Ordinal);
    private readonly HashSet<string> _configuredByClass = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<SyntaxNode>> _calls = new(StringComparer.Ordinal);
    private readonly List<SourceFile> _files = [.. projects.SelectMany(p => p.Files)];
    private readonly HashSet<string> _otherFiles = new(StringComparer.OrdinalIgnoreCase);
    private bool _hasOtherSources;
    private HashSet<string>? _enums;

    public CodeSettings Run()
    {
        var code = _files.Where(f => f.IsCode && (f.Text.Contains("onfig", StringComparison.Ordinal) || f.Text.Contains("Options", StringComparison.Ordinal)
                                                  || f.Text.Contains("GetSection", StringComparison.Ordinal) || f.Text.Contains("GetConnectionString", StringComparison.Ordinal))).ToList();
        foreach (var file in code)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CollectOptions(file);
        }

        foreach (var file in code)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var node in file.Root.DescendantNodes())
            {
                switch (node)
                {
                    case InvocationExpressionSyntax call:
                        ReadCall(call);
                        break;
                    case ElementAccessExpressionSyntax or IdentifierNameSyntax or MemberAccessExpressionSyntax:
                        break;
                    default:
                        continue;
                }

                if (node is ExpressionSyntax expression && MayBeConfig(expression) && Config(expression, null) is not null)
                {
                    foreach (var frame in Frames(expression))
                    {
                        if (Config(expression, frame) is { } config)
                        {
                            Consume(expression, config, frame);
                        }
                    }
                }
            }
        }

        foreach (var file in _files.Where(f => !f.IsCode))
        {
            ReadRazor(file);
        }

        var literals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in _files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (System.Text.RegularExpressions.Match match in CodeSettings.LiteralPattern.Matches(file.Text))
            {
                ReadLiteral(file, match, literals);
            }

            if (file.Error is { } error)
            {
                _notices.Add($"{file.Name}: {error}, so a setting it reads may not show.");
            }
        }

        foreach (var (name, places) in _injected.Where(i => !_bound.Contains(i.Key) && !_configuredByClass.Contains(i.Key) && !_setInCode.ContainsKey(i.Key)))
        {
            if (_index.Find(name, places[0].Type).Type is not null)
            {
                _notices.Add($"{Path.GetFileName(places[0].File)}:{places[0].Line} asks for the options {name}, and no code that gives them a section was found: they may have only their defaults.");
            }
        }

        foreach (var notice in projects.SelectMany(p => p.Notices))
        {
            _notices.Add(notice);
        }

        var host = projects[0];
        var isApp = host.Files.Any(f => f.IsCode && (f.Text.Contains("Main", StringComparison.Ordinal) || f.Text.Contains("Builder", StringComparison.Ordinal) || f.Name.Equals("Program.cs", StringComparison.OrdinalIgnoreCase))
                                        && (f.Root.Members.OfType<GlobalStatementSyntax>().Any() || EndpointProject.Main(f) is not null));
        var packages = projects.SelectMany(p => p.Packages).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new CodeSettings(
            [.. _reads.OrderBy(r => r.Key, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.File, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Line)],
            [.. _dynamic], literals, _followed, packages, [.. _notices],
            isApp ? null : $"{host.Name} isn't an app by itself: the ones that use it, which aren't read here, may use this setting.")
        {
            OtherFiles = [.. _otherFiles],
            HasOtherSources = _hasOtherSources,
        };
    }

    // ------------------------------------------------------------ what is done with a configuration object

    private static bool MayBeConfig(ExpressionSyntax expression) => expression switch
    {
        // The name of a member is seen with what is before it, and a method's name with its call.
        IdentifierNameSyntax { Parent: MemberAccessExpressionSyntax access } name => access.Expression == name,
        IdentifierNameSyntax { Parent: InvocationExpressionSyntax call } name => call.Expression != name,
        IdentifierNameSyntax name => name.Parent is not (QualifiedNameSyntax or NameColonSyntax or NameEqualsSyntax or TypeArgumentListSyntax or VariableDeclarationSyntax or ParameterSyntax),
        MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax call } access when call.Expression == access => false,
        MemberAccessExpressionSyntax => true,
        InvocationExpressionSyntax => true,
        _ => false,
    };

    private void Consume(ExpressionSyntax config, ConfigPath path, CallFrame? frame)
    {
        var node = Outer(config);
        switch (node.Parent)
        {
            case ElementAccessExpressionSyntax element when element.Expression == node && element.ArgumentList.Arguments is [var argument]:
                if (element.Parent is not AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression } assignment || assignment.Left != element)
                {
                    ReadValue(element, path.Add(Key(argument.Expression, frame)), frame);
                }

                break;
            case ConditionalAccessExpressionSyntax conditional when conditional.Expression == node:
                Conditional(conditional, path, frame);
                break;
            case MemberAccessExpressionSyntax access when access.Expression == node:
                if (access.Parent is InvocationExpressionSyntax call && call.Expression == access)
                {
                    ConsumeCall(call, access.Name, path, frame);
                }
                else if (access.Name.Identifier.ValueText == "Value")
                {
                    ReadValue(access, path, frame);
                }

                break;
            case ArgumentSyntax { Parent.Parent: { } receiver } argument:
                Hand(argument, receiver, path, frame);
                break;
            // A method that returns a section is followed at its calls.
            case ReturnStatementSyntax or ArrowExpressionClauseSyntax when ReturnsConfig(node):
                break;
            case ForEachStatementSyntax or ReturnStatementSyntax or YieldStatementSyntax or CollectionElementSyntax or InitializerExpressionSyntax:
                Cover(path, node, "the code takes the whole section");
                break;
            case ArrowExpressionClauseSyntax { Parent: MethodDeclarationSyntax or LocalFunctionStatementSyntax }:
                Cover(path, node, "a method returns the whole section");
                break;
        }
    }

    private void Conditional(ConditionalAccessExpressionSyntax conditional, ConfigPath path, CallFrame? frame)
    {
        switch (conditional.WhenNotNull)
        {
            case ElementBindingExpressionSyntax { ArgumentList.Arguments: [var argument] }:
                ReadValue(conditional, path.Add(Key(argument.Expression, frame)), frame);
                break;
            case InvocationExpressionSyntax { Expression: MemberBindingExpressionSyntax binding } call:
                ConsumeCall(call, binding.Name, path, frame);
                break;
            default:
                Cover(path, conditional, "the code reads it in a way this app doesn't follow");
                break;
        }
    }

    private void ConsumeCall(InvocationExpressionSyntax call, SimpleNameSyntax method, ConfigPath path, CallFrame? frame)
    {
        var arguments = call.ArgumentList.Arguments;
        var type = (method as GenericNameSyntax)?.TypeArgumentList.Arguments.FirstOrDefault();
        switch (method.Identifier.ValueText)
        {
            case "GetSection" or "GetRequiredSection":
                // The section is an expression of its own: what is done with it is seen there.
                if (method.Identifier.ValueText == "GetRequiredSection" && arguments is [var section] && path.Add(Key(section.Expression, frame)) is { IsExact: true } required)
                {
                    Add(required, false, SettingNeed.Required, "GetRequiredSection throws when the section is empty", call, frame);
                }

                break;
            case "GetValue" when type is not null && arguments.Count >= 1:
                ReadValue(call, path.Add(Key(arguments[0].Expression, frame)), frame, Resolve(type, frame), arguments.Count > 1);
                break;
            case "GetValue" when arguments is [{ Expression: TypeOfExpressionSyntax of }, var key, ..]:
                ReadValue(call, path.Add(Key(key.Expression, frame)), frame, of.Type, arguments.Count > 2);
                break;
            case "GetValue" when arguments is [var inferred, _]:
                ReadValue(call, path.Add(Key(inferred.Expression, frame)), frame, null, true);
                break;
            case "GetConnectionString" when arguments.Count == 1:
                ReadValue(call, path.Add(new("ConnectionStrings", true)).Add(Key(arguments[0].Expression, frame)), frame);
                break;
            case "Get" when type is not null:
                Bind(Resolve(type, frame), path, call, frame);
                break;
            case "Get" when arguments is [{ Expression: TypeOfExpressionSyntax of }, ..]:
                Bind(of.Type, path, call, frame);
                break;
            case "Bind" when arguments.Count >= 1:
                var keyed = arguments.Count > 1 && Outer(arguments[1].Expression) is not LambdaExpressionSyntax;
                var target = keyed ? path.Add(Key(arguments[0].Expression, frame)) : path;
                Bind(TypeOf(arguments[keyed ? 1 : 0].Expression), target, call, frame);
                break;
            case "Exists":
                Add(path, false, SettingNeed.Optional, "the code asks if the section exists", call, frame);
                break;
            case "GetReloadToken" or "ToString" or "Reload" or "GetHashCode" or "Equals" or "GetType" or "GetDebugView" or "Dispose":
                break;
            case "GetChildren" or "AsEnumerable":
                Cover(path, call, $"the code goes through the whole section with {method.Identifier.ValueText}()");
                break;
            // Adding a source: AddJsonFile and the like on builder.Configuration.
            case var name when name.StartsWith("Add", StringComparison.Ordinal) || name is "SetBasePath" or "Build":
                break;
            default:
                if (Methods(method.Identifier.ValueText).Count == 0)
                {
                    Cover(path, call, $"{method.Identifier.ValueText}() gets it, and it isn't in this solution");
                }

                break;
        }
    }

    /// <summary>A configuration object given to a method or a constructor.</summary>
    private void Hand(ArgumentSyntax argument, SyntaxNode receiver, ConfigPath path, CallFrame? frame)
    {
        if (receiver is BaseObjectCreationExpressionSyntax creation)
        {
            var type = (creation as ObjectCreationExpressionSyntax)?.Type
                       ?? (creation.Parent is EqualsValueClauseSyntax { Parent.Parent: VariableDeclarationSyntax { Type: var declared } } ? declared : null);
            var created = SourceIndex.SimpleName(type);
            if (created != "ServiceDescriptor" && (created.Length == 0 || _index.All(created).Count == 0))
            {
                Cover(path, argument, created.Length == 0 ? "a new object gets it" : $"new {created}() gets it, and it isn't in this solution");
            }

            return;
        }

        if (receiver is ConstructorInitializerSyntax or PrimaryConstructorBaseTypeSyntax)
        {
            // : base(configuration) of a class of the solution reads it there.
            if (receiver.Ancestors().OfType<TypeDeclarationSyntax>().First().BaseList?.Types.Any(b => _index.All(SourceIndex.SimpleName(b.Type)).Count > 0) != true)
            {
                Cover(path, argument, "the base class gets it, and it isn't in this solution");
            }

            return;
        }

        if (receiver is not InvocationExpressionSyntax call)
        {
            Cover(path, argument, "the code hands it to something this app doesn't follow");
            return;
        }

        var method = CalledName(call);
        var name = method?.Identifier.ValueText ?? string.Empty;
        var type0 = (method as GenericNameSyntax)?.TypeArgumentList.Arguments.FirstOrDefault();
        switch (name)
        {
            case "Configure" or "ConfigureAll" or "PostConfigure" when type0 is not null:
                Bind(Resolve(type0, frame), path, call, frame);
                break;
            case "Bind" when call.Expression is MemberAccessExpressionSyntax access:
                Bind(BuilderType(access.Expression, frame), path, call, frame);
                break;
            case "Configuration":
                // Serilog: ReadFrom.Configuration(configuration).
                var other = call.ArgumentList.Arguments.Where(a => a != argument).Select(a => Text(a.Expression, frame)).FirstOrDefault(t => t is not null);
                Cover(path.Add(new(other ?? "Serilog", true)), call, "Serilog reads the whole section");
                break;
            case var _ when s_sectionReaders.TryGetValue(name, out var section):
                var named = call.ArgumentList.Arguments.Where(a => a != argument).Select(a => Text(a.Expression, frame)).FirstOrDefault(t => t is not null);
                Cover(path.Path.Length == 0 && path.IsExact ? new(named ?? section, true) : path, call, $"{name}() reads the whole section");
                break;
            default:
                if (!s_neutral.Contains(name) && !Methods(name).Any(m => Parameters(m).Any(p => IsConfigType(p.Type) || TypeName(p.Type) == "object")))
                {
                    Cover(path, call, $"{name}() gets it, and it isn't in this solution");
                }

                break;
        }
    }

    /// <summary>Calls that name a section without a configuration object: BindConfiguration("Books").</summary>
    private void ReadCall(InvocationExpressionSyntax call)
    {
        if (call is { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "BindConfiguration" } access, ArgumentList.Arguments: [var section, ..] })
        {
            foreach (var frame in Frames(call))
            {
                Bind(BuilderType(access.Expression, frame), Key(section.Expression, frame), call, frame);
            }
        }
        else if (call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: var source } && call.ArgumentList.Arguments is [var first, ..]
                 && source is "AddJsonFile" or "AddXmlFile" or "AddIniFile")
        {
            var file = _index.Text(first.Expression);
            if (file is null || !Path.GetFileName(file).StartsWith("appsettings", StringComparison.OrdinalIgnoreCase))
            {
                if (file is not null || !first.Expression.ToString().Contains("appsettings", StringComparison.OrdinalIgnoreCase))
                {
                    _notices.Add($"Settings also come from {file ?? "a file whose name isn't plain in the code"} ({source}), which isn't read here.");
                    if (file is not null && source == "AddJsonFile")
                    {
                        _otherFiles.Add(file);
                    }
                    else
                    {
                        _hasOtherSources = true;
                    }
                }
            }
        }
        else if (call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: var store }
                 && store is "AddAzureKeyVault" or "AddAzureAppConfiguration" or "AddKeyPerFile" or "AddSystemsManager" or "AddInMemoryCollection")
        {
            _notices.Add($"Settings also come from {store}(): what is only there shows as not in the files.");
            _hasOtherSources = true;
        }
    }

    // ------------------------------------------------------------ reads

    private void ReadValue(ExpressionSyntax read, ConfigPath path, CallFrame? frame, TypeSyntax? type = null, bool hasDefault = false)
    {
        var (need, reason) = hasDefault ? (SettingNeed.Optional, "the code gives its own default") : NeedOf(read, type);
        var below = type is not null && !IsSimple(type);
        Add(path, below, below && need == SettingNeed.Expected ? SettingNeed.Unknown : need, reason, read, frame);
    }

    /// <summary>What the code around a value does when there is none.</summary>
    private static (SettingNeed Need, string Reason) NeedOf(ExpressionSyntax read, TypeSyntax? type)
    {
        var node = Outer(read);
        switch (node.Parent)
        {
            case BinaryExpressionSyntax coalesce when coalesce.IsKind(SyntaxKind.CoalesceExpression) && coalesce.Left == node:
                return Outer(coalesce.Right) is ThrowExpressionSyntax ? (SettingNeed.Required, "the code throws without it") : (SettingNeed.Optional, "the code gives its own default");
            case ConditionalAccessExpressionSyntax:
                return (SettingNeed.Optional, "the code works without it (?.)");
            case BinaryExpressionSyntax or IsPatternExpressionSyntax or SwitchExpressionSyntax or SwitchStatementSyntax:
                return (SettingNeed.Unknown, "the code compares it");
            case ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call }:
                return CalledName(call)?.Identifier.ValueText switch
                {
                    "ThrowIfNull" or "ThrowIfNullOrEmpty" or "ThrowIfNullOrWhiteSpace" => (SettingNeed.Required, "the code throws without it"),
                    "IsNullOrEmpty" or "IsNullOrWhiteSpace" or "TryParse" or "Equals" => (SettingNeed.Unknown, "the code checks it"),
                    _ => Silent(type),
                };
            case EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax variable } when IsChecked(variable.Identifier.ValueText, variable):
                return (SettingNeed.Unknown, "the code checks it afterwards");
            case AssignmentExpressionSyntax { Left: var left } assignment when assignment.IsKind(SyntaxKind.CoalesceAssignmentExpression)
                                                                                 || IsChecked(SourceIndex.SimpleName(left), assignment):
                return (SettingNeed.Unknown, "the code checks it afterwards");
            default:
                return Silent(type);
        }
    }

    private static (SettingNeed Need, string Reason) Silent(TypeSyntax? type) => type switch
    {
        NullableTypeSyntax => (SettingNeed.Optional, "it may be absent (the type is nullable)"),
        PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.BoolKeyword } => (SettingNeed.Optional, "false without a value"),
        PredefinedTypeSyntax { Keyword.RawKind: not (int)SyntaxKind.StringKeyword and not (int)SyntaxKind.ObjectKeyword } => (SettingNeed.Expected, "zero without a value"),
        _ => (SettingNeed.Expected, "empty without a value, and the code doesn't check it there"),
    };

    /// <summary>The code around it compares the variable, gives it a default or throws.</summary>
    private static bool IsChecked(string name, SyntaxNode at)
    {
        var scope = at.Ancestors().FirstOrDefault(a => a is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or CompilationUnitSyntax or AccessorDeclarationSyntax);
        return scope is not null && scope.DescendantNodes().OfType<IdentifierNameSyntax>().Any(i => i.Identifier.ValueText == name && Outer(i) is var use && use.Parent switch
        {
            BinaryExpressionSyntax b => b.IsKind(SyntaxKind.EqualsExpression) || b.IsKind(SyntaxKind.NotEqualsExpression) || (b.IsKind(SyntaxKind.CoalesceExpression) && b.Left == use),
            IsPatternExpressionSyntax or ConditionalAccessExpressionSyntax or SwitchExpressionSyntax or SwitchStatementSyntax => true,
            AssignmentExpressionSyntax a => a.IsKind(SyntaxKind.CoalesceAssignmentExpression),
            ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call } => CalledName(call)?.Identifier.ValueText is "IsNullOrEmpty" or "IsNullOrWhiteSpace" or "TryParse"
                or "ThrowIfNull" or "ThrowIfNullOrEmpty" or "ThrowIfNullOrWhiteSpace",
            _ => false,
        });
    }

    private void Cover(ConfigPath path, SyntaxNode at, string reason)
    {
        if (path.Path.Length == 0 || !path.IsExact)
        {
            var place = Place(at);
            _dynamic.Add(new(path.Path, true, SettingNeed.Unknown, $"{Capital(reason)} ({Path.GetFileName(place.File)}:{place.Line}): which settings it reads can't be told.", place.File, place.Line));
            return;
        }

        Add(path, true, SettingNeed.Unknown, reason, at, null);
    }

    private void Add(ConfigPath path, bool below, SettingNeed need, string reason, SyntaxNode at, CallFrame? frame)
    {
        var place = Place(at);
        if (!path.IsExact)
        {
            _dynamic.Add(new(path.Path, true, SettingNeed.Unknown, $"{Path.GetFileName(place.File)}:{place.Line} reads a setting whose name is only known when the app runs.", place.File, place.Line));
            return;
        }

        if (path.Path.Length > 0)
        {
            var sure = frame is null || IsSure(frame);
            _reads.Add(new(path.Path, below, sure ? need : SettingNeed.Unknown, Capital(reason), place.File, place.Line));
        }
    }

    private static bool IsSure(CallFrame frame)
    {
        for (var f = frame; f is not null; f = f.Parent)
        {
            if (!f.IsSure)
            {
                return false;
            }
        }

        return true;
    }

    private static (string File, int Line) Place(SyntaxNode node)
    {
        // A call chain over many lines: the line of the last name, not of the first.
        var at = node is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } ? access.Name : node;
        return (node.SyntaxTree.FilePath, at.GetLocation().GetLineSpan().StartLinePosition.Line + 1);
    }

    private static string Capital(string text) => text.Length > 0 && char.IsLower(text[0]) && !text.Contains("() gets it", StringComparison.Ordinal) ? char.ToUpperInvariant(text[0]) + text[1..] : text;
}
