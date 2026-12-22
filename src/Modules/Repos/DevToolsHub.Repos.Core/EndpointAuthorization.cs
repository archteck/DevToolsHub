using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DevToolsHub.Repos.Core;

internal enum AuthFactKind
{
    /// <summary>[Authorize] or RequireAuthorization, with the policies in <see cref="AuthFact.Policies"/>.</summary>
    Authorize,

    /// <summary>The same, but only sometimes, or with a policy that can't be read.</summary>
    MaybeAuthorize,

    Anonymous,

    MaybeAnonymous,

    /// <summary>Something that may check the user, or change who can call it, in a way that can't be read.</summary>
    Unclear,

    /// <summary>ShortCircuit(): the authorization middleware, and so the fallback policy, never runs.</summary>
    SkipsFallback,
}

/// <param name="Policies">Null: the default policy. Otherwise every one of them has to pass.</param>
/// <param name="HasRoles">Roles are asked for: that alone refuses users who aren't signed in.</param>
internal sealed record AuthFact(AuthFactKind Kind, string Text, IReadOnlyList<PolicyRef>? Policies = null, bool HasRoles = false)
{
    /// <summary>The same fact when it only applies sometimes.</summary>
    public AuthFact OnlyWhen(string condition) => Kind switch
    {
        AuthFactKind.Authorize => this with { Kind = AuthFactKind.MaybeAuthorize, Text = $"{Text}, only when {condition}" },
        AuthFactKind.Anonymous => this with { Kind = AuthFactKind.MaybeAnonymous, Text = $"{Text}, only when {condition}" },
        AuthFactKind.SkipsFallback => this,
        _ => this with { Text = $"{Text}, only when {condition}" },
    };
}

/// <summary>A policy an endpoint asks for: by <paramref name="Name"/>, written in place (<paramref name="Inline"/>), or neither when the name can't be read.</summary>
internal sealed record PolicyRef(string? Name, PolicyRule? Inline, string Text);

/// <summary>What a policy does with a user who isn't signed in.</summary>
/// <param name="Refuses">True only when the code shows it refuses them.</param>
/// <param name="UsesDefault">It is the default policy, whatever that is.</param>
internal sealed record PolicyRule(bool Refuses, string? Problem = null, bool UsesDefault = false, bool IsNone = false);

/// <summary>The policies an app registers, and the decision for each endpoint.</summary>
internal sealed class PolicyBook
{
    private readonly Dictionary<string, PolicyRule> _named = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(PolicyRule Rule, string? Doubt)> _default = [];
    private readonly List<(PolicyRule Rule, string? Doubt)> _fallback = [];

    /// <summary>Why a fallback policy may not run, or null.</summary>
    public string? FallbackProblem { get; set; }

    public bool HasFallback => _fallback.Count > 0;

    public void AddNamed(string name, PolicyRule rule, string? doubt)
    {
        var added = doubt is null ? rule : new PolicyRule(false, doubt);
        // The same name twice (one for development, say): it only counts when both refuse.
        _named[name] = _named.TryGetValue(name, out var old) && !old.Refuses ? old : added;
    }

    public void SetDefault(PolicyRule rule, string? doubt) => _default.Add((rule, doubt));

    public void SetFallback(PolicyRule rule, string? doubt) => _fallback.Add((rule, doubt));

    private PolicyRule Default => Last(_default) ?? new PolicyRule(true);

    private static PolicyRule? Last(List<(PolicyRule Rule, string? Doubt)> set) =>
        set.Count == 0 ? null
        : set.Find(s => s.Doubt is not null) is { Doubt: { } doubt } ? new PolicyRule(false, doubt)
        : set[^1].Rule;

    private PolicyRule Fallback
    {
        get
        {
            var rule = Last(_fallback) ?? new PolicyRule(false, IsNone: true);
            return rule.UsesDefault ? Default : rule;
        }
    }

    /// <summary>Null when the fact surely refuses users who aren't signed in; otherwise why that isn't sure.</summary>
    private string? Doubt(AuthFact fact)
    {
        if (fact.HasRoles)
        {
            return null;
        }

        if (fact.Policies is null)
        {
            return Default.Refuses ? null : "the default policy was changed: " + (Default.Problem ?? "it may let users in without a login");
        }

        string? doubt = null;
        foreach (var policy in fact.Policies)
        {
            var rule = policy.Inline ?? (policy.Name is null ? new PolicyRule(false, $"the policy name {policy.Text} can't be read from the code")
                : _named.GetValueOrDefault(policy.Name) ?? new PolicyRule(false, $"the policy \"{policy.Name}\" isn't defined in this code"));
            rule = rule.UsesDefault ? Default : rule;
            if (rule.Refuses)
            {
                return null;
            }

            doubt ??= rule.Problem ?? $"the policy {policy.Text} may let users in without a login";
        }

        return doubt;
    }

    /// <summary>
    /// The decision ASP.NET Core would take. AllowAnonymous anywhere wins over every [Authorize]; the fallback policy
    /// only counts when there is neither; and only what surely refuses is <see cref="EndpointAccess.Protected"/>.
    /// </summary>
    public (EndpointAccess Access, List<string> Reasons, List<string> Notes) Decide(IReadOnlyCollection<AuthFact> facts, bool useFallback = true)
    {
        var notes = new List<string>();
        var asks = facts.Where(f => f.Kind == AuthFactKind.Authorize).ToList();
        var anonymous = facts.Where(f => f.Kind == AuthFactKind.Anonymous).Select(f => f.Text).Distinct().ToList();
        if (anonymous.Count > 0)
        {
            if (asks.Count > 0)
            {
                notes.Add($"{asks[0].Text} has no effect: AllowAnonymous always wins.");
            }

            return (EndpointAccess.Anonymous, anonymous, notes);
        }

        var unclear = facts.Where(f => f.Kind == AuthFactKind.Unclear).Select(f => f.Text).Distinct().ToList();
        var maybeAnonymous = facts.Where(f => f.Kind == AuthFactKind.MaybeAnonymous).Select(f => f.Text).Distinct().ToList();
        if (maybeAnonymous.Count > 0)
        {
            return (EndpointAccess.Unknown, maybeAnonymous, notes);
        }

        var sure = asks.Where(f => Doubt(f) is null).Select(f => f.Text).Distinct().ToList();
        if (sure.Count > 0)
        {
            return (EndpointAccess.Protected, sure, notes);
        }

        var maybe = asks.Select(f => $"{f.Text}: {Doubt(f)}")
            .Concat(facts.Where(f => f.Kind == AuthFactKind.MaybeAuthorize).Select(f => f.Text)).Distinct().ToList();
        if (maybe.Count > 0)
        {
            return (EndpointAccess.Unknown, maybe, notes);
        }

        var fallback = Fallback;
        if (useFallback && !fallback.IsNone && !facts.Any(f => f.Kind == AuthFactKind.SkipsFallback))
        {
            var problem = FallbackProblem ?? (fallback.Refuses ? null : fallback.Problem ?? "it may let users in without a login");
            if (problem is not null)
            {
                return (EndpointAccess.Unknown, [$"Only the fallback policy covers it, and {problem}", .. unclear], notes);
            }

            return unclear.Count == 0
                ? (EndpointAccess.Protected, ["The fallback policy of the app"], notes)
                : (EndpointAccess.Unknown, ["Only the fallback policy covers it", .. unclear], notes);
        }

        if (facts.Any(f => f.Kind == AuthFactKind.SkipsFallback) && HasFallback)
        {
            notes.Add("ShortCircuit() leaves out the fallback policy of the app.");
        }

        return unclear.Count > 0
            ? (EndpointAccess.Unknown, unclear, notes)
            : (EndpointAccess.NotDefined, ["No [Authorize], RequireAuthorization, AllowAnonymous or fallback policy found"], notes);
    }
}

/// <summary>Reads authorization out of attributes, policies and filters.</summary>
internal static partial class AuthReader
{
    private static readonly HashSet<string> s_refusing = new(StringComparer.Ordinal) { "RequireAuthenticatedUser", "RequireRole", "RequireClaim", "RequireUserName" };

    // Attributes of ASP.NET Core and .NET whose name looks like a check and isn't one.
    private static readonly HashSet<string> s_neutral = new(StringComparer.Ordinal)
    {
        "ValidateAntiForgeryToken", "AutoValidateAntiforgeryToken", "IgnoreAntiforgeryToken", "RequireAntiforgeryToken", "RequireHttps",
        "RequiredScopeOrAppPermissionMetadata", "RequiresUnreferencedCode", "RequiresDynamicCode",
        "RequestTimeout", "RequestSizeLimit", "RequestFormLimits", "SkipStatusCodePages",
    };

    [GeneratedRegex("auth|permission|role|polic|claim|access|api_?key|secur|protect|login|signin|signedin|token|admin|require", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HintPattern { get; }

    [GeneratedRegex(@"Unauthorized|Forbid|Challenge|IsAuthenticated|AuthorizeAsync|\b40[13]\b", RegexOptions.CultureInvariant)]
    private static partial Regex CheckPattern { get; }

    /// <summary>The name suggests that it checks who the user is.</summary>
    public static bool LooksLikeCheck(string name) => !s_neutral.Contains(name) && HintPattern.IsMatch(name);

    /// <summary>The code answers 401 or 403, or asks who the user is.</summary>
    public static bool ChecksUser(string code) => CheckPattern.IsMatch(code);

    /// <summary>The code says who may call something.</summary>
    public static bool SetsRules(string code) => code.Contains("Authoriz", StringComparison.Ordinal) || code.Contains("AllowAnonymous", StringComparison.Ordinal);

    public static string Name(AttributeSyntax attribute) => Trim(SourceIndex.SimpleName(attribute.Name));

    private static string Trim(string name) =>
        name.Length > 9 && name.EndsWith("Attribute", StringComparison.Ordinal) ? name[..^9] : name;

    /// <summary>What an attribute says about who can call the code under it; null when it says nothing.</summary>
    public static AuthFact? Read(AttributeSyntax attribute, string where, SourceIndex index)
    {
        var name = Name(attribute);
        var text = $"[{Flat(attribute.ToString().Replace("Microsoft.AspNetCore.Authorization.", string.Empty, StringComparison.Ordinal))}] on {where}";
        var found = index.Find(name + "Attribute", attribute);
        if (found.IsNone)
        {
            found = index.Find(name, attribute);
        }

        if (found.IsNone)
        {
            switch (name)
            {
                case "Authorize":
                    return Authorize(attribute, text, index);
                case "AllowAnonymous":
                    return new AuthFact(AuthFactKind.Anonymous, text);
                case "TypeFilter" or "ServiceFilter":
                    return FilterFact(attribute, text, index);
                default:
                    return LooksLikeCheck(name) ? new AuthFact(AuthFactKind.Unclear, $"{text} comes from a package and may check the user") : null;
            }
        }

        if (found.Type is not { } type)
        {
            return LooksLikeCheck(name) ? new AuthFact(AuthFactKind.Unclear, $"{text}: more than one type has that name") : null;
        }

        return ReadOwn(attribute, type, name, text, index);
    }

    /// <summary>An attribute written in the solution: what it derives from says what it does.</summary>
    private static AuthFact? ReadOwn(AttributeSyntax attribute, SourceType type, string name, string text, SourceIndex index)
    {
        var bases = index.Bases(type, out _, out var outside);
        var names = bases.SelectMany(b => b.BaseNames).Concat(outside).Select(Trim).ToHashSet(StringComparer.Ordinal);
        if (names.Contains("AllowAnonymous") || names.Contains("IAllowAnonymous"))
        {
            return new AuthFact(AuthFactKind.Anonymous, text);
        }

        if (names.Contains("Authorize"))
        {
            // Without code of its own it is [Authorize] with another name; with some, the policy is made there.
            var code = bases.SelectMany(b => b.Declarations).SelectMany(d => d.DescendantNodes()).ToList();
            var policies = new List<PolicyRef>();
            var roles = false;
            foreach (var initializer in code.OfType<ConstructorInitializerSyntax>().Where(c => c.IsKind(SyntaxKind.BaseConstructorInitializer) && c.ArgumentList.Arguments.Count > 0))
            {
                policies.Add(Named(initializer.ArgumentList.Arguments[0].Expression, index));
            }

            foreach (var assignment in code.OfType<AssignmentExpressionSyntax>())
            {
                var property = SourceIndex.SimpleName(assignment.Left);
                if (property == "Policy")
                {
                    policies.Add(Named(assignment.Right, index));
                }

                roles |= property == "Roles" && index.Text(assignment.Right) is { Length: > 0 };
            }

            if (policies.Count > 0 || roles)
            {
                return new AuthFact(AuthFactKind.Authorize, text, policies.Count > 0 ? policies : null, roles);
            }

            return Authorize(attribute, text, index, ownConstructor: true);
        }

        if (names.Contains("IAuthorizeData") || names.Contains("IAuthorizationRequirementData"))
        {
            return new AuthFact(AuthFactKind.MaybeAuthorize, $"{text} has its own rules");
        }

        return names.Contains("IAuthorizationFilter") || names.Contains("IAsyncAuthorizationFilter") || LooksLikeCheck(name)
               || bases.SelectMany(b => b.Declarations).Any(d => ChecksUser(d.ToString()))
            ? new AuthFact(AuthFactKind.Unclear, $"{text} runs its own check")
            : null;
    }

    private static AuthFact Authorize(AttributeSyntax attribute, string text, SourceIndex index, bool ownConstructor = false)
    {
        List<PolicyRef>? policies = null;
        var roles = false;
        foreach (var argument in attribute.ArgumentList?.Arguments ?? [])
        {
            var name = argument.NameEquals?.Name.Identifier.ValueText ?? argument.NameColon?.Name.Identifier.ValueText;
            if (name is null && ownConstructor)
            {
                continue;
            }

            switch (name)
            {
                case null or "Policy" or "policy":
                    if (!argument.Expression.IsKind(SyntaxKind.NullLiteralExpression))
                    {
                        (policies ??= []).Add(Named(argument.Expression, index));
                    }

                    break;
                case "Roles":
                    // Roles = "" asks for nothing; a constant that can't be read is still a constant with roles.
                    roles = index.Text(argument.Expression) is not { } value || value.Split(',').Any(r => r.Trim().Length > 0);
                    break;
            }
        }

        // An empty policy name is the same as none.
        policies?.RemoveAll(p => p.Name is { Length: 0 });
        return new AuthFact(AuthFactKind.Authorize, text, policies is { Count: > 0 } ? policies : null, roles);
    }

    public static PolicyRef Named(ExpressionSyntax name, SourceIndex index, Func<ExpressionSyntax, string?>? text = null) =>
        new((text ?? index.Text)(name), null, Flat(name.ToString()));

    /// <summary>[TypeFilter(typeof(X))] and [ServiceFilter&lt;X&gt;].</summary>
    private static AuthFact? FilterFact(AttributeSyntax attribute, string text, SourceIndex index)
    {
        var type = attribute.DescendantNodes().OfType<TypeOfExpressionSyntax>().FirstOrDefault()?.Type
                   ?? attribute.DescendantNodes().OfType<TypeArgumentListSyntax>().FirstOrDefault()?.Arguments.FirstOrDefault();
        return type is null || FilterChecks(type, index) ? new AuthFact(AuthFactKind.Unclear, $"{text} may check the user") : null;
    }

    /// <summary>True when a filter may refuse a user, from its name or its code.</summary>
    public static bool FilterChecks(TypeSyntax type, SourceIndex index)
    {
        if (LooksLikeCheck(SourceIndex.SimpleName(type)))
        {
            return true;
        }

        var found = index.Find(SourceIndex.SimpleName(type), type);
        return found.IsAmbiguous || (found.Type is { } own
            && index.Bases(own, out _, out _).SelectMany(b => b.Declarations).Any(d => ChecksUser(d.ToString())));
    }

    /// <summary>
    /// What a policy does, from the lambda or the builder that makes it. Only calls that surely run and surely refuse
    /// users who aren't signed in count; RequireAssertion and requirements of the app's own don't.
    /// </summary>
    public static PolicyRule Policy(ExpressionSyntax expression, int depth = 0)
    {
        switch (expression)
        {
            case LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.NullLiteralExpression):
                return new PolicyRule(false, "it has no requirement", IsNone: true);
            case ParenthesizedExpressionSyntax inner:
                return Policy(inner.Expression, depth);
            case PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } bang:
                return Policy(bang.Operand, depth);
            case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "DefaultPolicy" }:
                return new PolicyRule(false, UsesDefault: true);
            case IdentifierNameSyntax name when depth < 4:
                var owner = name.Ancestors().FirstOrDefault(a => a is BaseMethodDeclarationSyntax or CompilationUnitSyntax);
                var declared = owner?.DescendantNodes().OfType<VariableDeclaratorSyntax>()
                    .Where(v => v.Identifier.ValueText == name.Identifier.ValueText && v.Initializer is not null).ToList();
                var changed = owner?.DescendantNodes().OfType<AssignmentExpressionSyntax>().Any(a => a.Left is IdentifierNameSyntax l && l.Identifier.ValueText == name.Identifier.ValueText);
                return declared is { Count: 1 } && changed == false
                    ? Policy(declared[0].Initializer!.Value, depth + 1)
                    : new PolicyRule(false, $"the policy in \"{name}\" can't be followed");
        }

        SyntaxNode? body = expression switch
        {
            LambdaExpressionSyntax lambda => lambda.Body,
            InvocationExpressionSyntax or ObjectCreationExpressionSyntax => expression,
            _ => null,
        };
        if (body is null)
        {
            return new PolicyRule(false, $"the policy {Flat(expression.ToString())} can't be followed");
        }

        foreach (var call in body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
        {
            if (call.Expression is MemberAccessExpressionSyntax member && s_refusing.Contains(member.Name.Identifier.ValueText) && AlwaysRuns(call, body))
            {
                return new PolicyRule(true);
            }
        }

        return new PolicyRule(false, "a policy with its own code decides, without RequireAuthenticatedUser, RequireRole or RequireClaim");
    }

    private static bool AlwaysRuns(SyntaxNode node, SyntaxNode body)
    {
        for (var at = node; at != body && at.Parent is { } parent; at = parent)
        {
            if (parent is IfStatementSyntax or ConditionalExpressionSyntax or SwitchSectionSyntax or SwitchExpressionArmSyntax or AnonymousFunctionExpressionSyntax
                or CatchClauseSyntax or ForEachStatementSyntax or ForStatementSyntax or WhileStatementSyntax or LocalFunctionStatementSyntax && parent != body)
            {
                return false;
            }

            // After an early return it may not run.
            if (parent is BlockSyntax block && block.Statements.TakeWhile(s => s != at).Any(s => s.DescendantNodesAndSelf().OfType<ReturnStatementSyntax>().Any()))
            {
                return false;
            }
        }

        // "Combine(other).RequireRole(...)" only adds; an object built elsewhere and not returned is the caller's problem.
        return true;
    }

    /// <summary>One line, not too long.</summary>
    public static string Flat(string code)
    {
        var text = SpacePattern.Replace(code, " ").Trim();
        return text.Length > 90 ? text[..87] + "..." : text;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpacePattern { get; }
}
