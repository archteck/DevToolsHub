using System.Text;
using System.Text.RegularExpressions;
using Microsoft.OpenApi;

namespace DevToolsHub.HttpFile.Core.Services.OpenApi;

/// <summary>
/// Compares two versions of an OpenAPI description and says what each change does to a client written for the old one:
/// generated with Kiota, NSwag or OpenAPI Generator, or by hand. It only reads the descriptions, never calls the API.
/// </summary>
public static partial class OpenApiComparer
{
    [GeneratedRegex(@"\{(?<name>[^{}/]+)\}")]
    private static partial Regex PathParameter();

    [GeneratedRegex(@"(?<=/)v\d+(\.\d+)*(?=/|$)", RegexOptions.IgnoreCase)]
    private static partial Regex VersionSegment();

    /// <summary>Reads both descriptions, each from a file path or an http(s) URL, and compares them.</summary>
    /// <exception cref="InvalidDataException">One of them isn't an OpenAPI description: the message says which.</exception>
    public static async Task<OpenApiComparison> CompareAsync(string oldPathOrUrl, string newPathOrUrl, HttpClient? http = null, CancellationToken cancellationToken = default)
    {
        var before = await ReadAsync("old", oldPathOrUrl, http, cancellationToken).ConfigureAwait(false);
        var after = await ReadAsync("new", newPathOrUrl, http, cancellationToken).ConfigureAwait(false);
        return await Task.Run(() => Compare(before, after, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The same, for descriptions that <paramref name="read"/> knows how to get; it gives null for paths and URLs.</summary>
    public static async Task<OpenApiComparison> CompareAsync(string oldSource, string newSource, Func<string, CancellationToken, Task<(byte[] Description, string Version)?>> read, HttpClient? http = null, CancellationToken cancellationToken = default)
    {
        var before = await ReadAsync("old", oldSource, http, cancellationToken, read).ConfigureAwait(false);
        var after = await ReadAsync("new", newSource, http, cancellationToken, read).ConfigureAwait(false);
        return await Task.Run(() => Compare(before, after, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Compares two descriptions that are already in memory, as JSON or YAML.</summary>
    public static async Task<OpenApiComparison> CompareTextAsync(string oldText, string newText, CancellationToken cancellationToken = default) => Compare(
        await OpenApiSource.ParseAsync(Encoding.UTF8.GetBytes(oldText), null, "old", cancellationToken).ConfigureAwait(false),
        await OpenApiSource.ParseAsync(Encoding.UTF8.GetBytes(newText), null, "new", cancellationToken).ConfigureAwait(false),
        cancellationToken);

    private static async Task<OpenApiSource> ReadAsync(string which, string pathOrUrl, HttpClient? http, CancellationToken cancellationToken,
        Func<string, CancellationToken, Task<(byte[] Description, string Version)?>>? read = null)
    {
        try
        {
            if (read is not null && await read(pathOrUrl, cancellationToken).ConfigureAwait(false) is var (description, version))
            {
                return await OpenApiSource.ParseAsync(description, null, Path.GetFileName(pathOrUrl), cancellationToken).ConfigureAwait(false) with { Version = version };
            }

            return await OpenApiSource.ReadAsync(pathOrUrl, http, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or InvalidDataException or ArgumentException
                                       or NotSupportedException or InvalidOperationException or System.Text.Json.JsonException
                                   || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new InvalidDataException($"Couldn't read the {which} version: {ex.Message}", ex);
        }
    }

    internal static OpenApiComparison Compare(OpenApiSource before, OpenApiSource after, CancellationToken cancellationToken = default)
    {
        var comparer = new Comparison(before.Document, after.Document);
        comparer.Run(cancellationToken);
        var notices = new List<string>();
        notices.AddRange(before.Warnings.Select(w => "Old version: " + w));
        notices.AddRange(after.Warnings.Select(w => "New version: " + w));
        notices.AddRange(comparer.Notices());
        return new OpenApiComparison(NameOf(before), NameOf(after), comparer.OldOperations.Count, comparer.NewOperations.Count, comparer.Changes(), notices);
    }

    private static string NameOf(OpenApiSource source)
    {
        var title = source.Document.Info?.Title is { Length: > 0 } t ? t : source.Name;
        var name = source.Document.Info?.Version is { Length: > 0 } version ? $"{title} {version}" : title;
        return source.Version.Length > 0 ? $"{name} ({source.Version})" : name;
    }

    private sealed record Operation(string Path, HttpMethod Method, IOpenApiPathItem Item, OpenApiOperation Description)
    {
        public string Label { get; } = $"{Method.Method.ToUpperInvariant()} {Path}";

        /// <summary>The path without the names of its parameters: they don't travel.</summary>
        public string Template { get; } = PathParameter().Replace(Path, "{}");
    }

    private sealed class Comparison(OpenApiDocument before, OpenApiDocument after)
    {
        private const string LocationRequest = "request body";

        private readonly OpenApiSchemaComparer _schemas = new();
        private readonly Dictionary<OpenApiChange, List<string>> _operations = [];
        private readonly List<OpenApiChange> _order = [];
        private readonly List<string> _renamed = [];
        private readonly List<string> _renamedOperations = [];

        public List<Operation> OldOperations { get; } = Read(before);

        public List<Operation> NewOperations { get; } = Read(after);

        private static List<Operation> Read(OpenApiDocument document) =>
            [.. document.Paths.SelectMany(p => (p.Value.Operations ?? []).Select(o => new Operation(p.Key, o.Key, p.Value, o.Value)))];

        public void Run(CancellationToken cancellationToken)
        {
            CompareServers();
            var old = OldOperations.ToList();
            var now = NewOperations.ToList();
            var pairs = new List<(Operation Old, Operation New)>();
            Pair(o => o.Label, null);
            Pair(o => $"{o.Method} {o.Template}", null);
            Pair(o => $"{o.Method} {o.Template.TrimEnd('/').ToUpperInvariant()}", (o, n) => new OpenApiChange(OpenApiImpact.MayBreak, string.Empty, "Address written another way", o.Path, n.Path,
                "ASP.NET Core takes both, but other servers, proxies and caches can tell them apart"));
            Pair(o => $"{o.Method} {VersionSegment().Replace(o.Template, "v*").TrimEnd('/').ToUpperInvariant()}", (o, n) => new OpenApiChange(OpenApiImpact.MayBreak, string.Empty, "Version in the address changed",
                VersionSegment().Match(o.Path).Value, VersionSegment().Match(n.Path).Value, "Clients of the old version stop working if its addresses are taken down"));
            Pair(o => o.Description.OperationId is { Length: > 0 } id ? id : null, (o, n) => new OpenApiChange(OpenApiImpact.Breaks, string.Empty, "Moved to another address", o.Label, n.Label,
                "It has the same operationId, so it is probably the same operation. Clients call the old address and don't find it"));

            foreach (var (o, n) in pairs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                CompareOperation(o, n);
            }

            foreach (var gone in old)
            {
                Add(new OpenApiChange(OpenApiImpact.Breaks, string.Empty, "Operation removed", gone.Label, null, "Clients that call it get an error"), gone.Label);
            }

            foreach (var added in now)
            {
                Add(new OpenApiChange(OpenApiImpact.Safe, string.Empty, "New operation", null, added.Label, "Clients don't have to change"), added.Label);
            }

            void Pair(Func<Operation, string?> key, Func<Operation, Operation, OpenApiChange>? change)
            {
                // Only when the key names one operation on each side: a guess between two would hide a removed one.
                var news = now.GroupBy(o => key(o) ?? string.Empty, StringComparer.Ordinal).Where(g => g.Key.Length > 0).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
                foreach (var group in old.GroupBy(o => key(o) ?? string.Empty, StringComparer.Ordinal).ToList())
                {
                    if (group.Count() == 1 && news.TryGetValue(group.Key, out var candidates) && candidates.Count == 1)
                    {
                        var (o, n) = (group.First(), candidates[0]);
                        pairs.Add((o, n));
                        old.Remove(o);
                        now.Remove(n);
                        if (change is not null)
                        {
                            Add(change(o, n), o.Label);
                        }
                    }
                }
            }
        }

        public IReadOnlyList<OpenApiChange> Changes()
        {
            var changes = _order.Select(c => c with { Operations = _operations[c] }).ToList();
            if (_renamed.Count > 0)
            {
                changes.Add(new OpenApiChange(OpenApiImpact.MayBreak, "operationId", _renamed.Count == 1 ? "Name of the operation changed" : "Names of operations changed", null, null,
                    "Calls still work and Kiota doesn't use it, but NSwag and OpenAPI Generator name the methods after it: code that calls them stops compiling once the client is generated again")
                {
                    Operations = _renamedOperations,
                    Details = _renamed,
                });
            }

            return [.. changes.OrderBy(c => c.Impact)];
        }

        public IEnumerable<string> Notices()
        {
            if (OldOperations.Count == 0)
            {
                yield return "The old version has no operations.";
            }

            if (NewOperations.Count == 0)
            {
                yield return "The new version has no operations.";
            }

            if (_schemas.Unresolved.Count > 0)
            {
                yield return $"{_schemas.Unresolved.Count} reference(s) lead to another file or to nothing, so what is behind them wasn't compared: {string.Join(", ", _schemas.Unresolved.Take(5))}{(_schemas.Unresolved.Count > 5 ? "..." : string.Empty)}";
            }

            if (before.Webhooks is { Count: > 0 } || after.Webhooks is { Count: > 0 } || OldOperations.Concat(NewOperations).Any(o => o.Description.Callbacks is { Count: > 0 }))
            {
                yield return "Webhooks and callbacks aren't compared.";
            }

            if (!HasLogin(before, OldOperations) && !HasLogin(after, NewOperations))
            {
                yield return "Neither version says how clients log in, so a change there can't be seen.";
            }
        }

        private static bool HasLogin(OpenApiDocument document, List<Operation> operations) =>
            document.Security is { Count: > 0 } || operations.Exists(o => o.Description.Security is { Count: > 0 });

        private void Add(OpenApiChange change, string operation)
        {
            if (!_operations.TryGetValue(change, out var operations))
            {
                _operations[change] = operations = [];
                _order.Add(change);
            }

            if (operation.Length > 0 && !operations.Contains(operation))
            {
                operations.Add(operation);
            }
        }

        private void CompareServers()
        {
            var old = Addresses(before);
            var now = Addresses(after);
            if (old.Count == 0 || now.Count == 0)
            {
                return;
            }

            foreach (var gone in old.Where(o => !now.Exists(n => SameServer(o, n))))
            {
                Add(new OpenApiChange(OpenApiImpact.MayBreak, "server", "Server address no longer listed", gone, string.Join(", ", now),
                    "Generated clients start with the first address of the description, unless your code sets another"), string.Empty);
            }

            static List<string> Addresses(OpenApiDocument document) =>
                [.. (document.Servers ?? []).Select(s => s.Url?.TrimEnd('/')).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];
        }

        // The description of an app running on the developer's machine names localhost: only the path counts then.
        private static bool SameServer(string a, string b)
        {
            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var (absoluteA, absoluteB) = (Absolute(a), Absolute(b));
            return (absoluteA is null || absoluteB is null || absoluteA.IsLoopback || absoluteB.IsLoopback)
                && string.Equals(PathOf(a, absoluteA), PathOf(b, absoluteB), StringComparison.OrdinalIgnoreCase);

            static Uri? Absolute(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri : null;

            static string PathOf(string url, Uri? absolute) => (absolute?.AbsolutePath ?? url).Trim('/');
        }

        private void CompareOperation(Operation o, Operation n)
        {
            var findings = new OpenApiFindings();
            OpenApiSchemaComparer.CompareDeprecated(o.Description.Deprecated, n.Description.Deprecated, string.Empty, findings);
            CompareParameters(o, n, findings);
            CompareRequest(o.Description.RequestBody, n.Description.RequestBody, findings);
            CompareResponses(o.Description.Responses ?? [], n.Description.Responses ?? [], findings);
            CompareLogin(o.Description.Security ?? before.Security, n.Description.Security ?? after.Security, findings);
            if (o.Description.OperationId is { Length: > 0 } id && id != n.Description.OperationId)
            {
                _renamed.Add($"{o.Label}: {id} → {n.Description.OperationId ?? "none"}");
                _renamedOperations.Add(o.Label);
            }

            // The changes of every schema it reaches.
            var seen = new HashSet<OpenApiFindings> { findings };
            var pending = new Queue<OpenApiFindings>([findings]);
            while (pending.TryDequeue(out var one))
            {
                foreach (var change in one.Changes)
                {
                    Add(change, o.Label);
                }

                foreach (var used in one.Uses.Where(seen.Add))
                {
                    pending.Enqueue(used);
                }
            }
        }

        // ------------------------------------------------------------ parameters

        private void CompareParameters(Operation o, Operation n, OpenApiFindings findings)
        {
            var old = Parameters(o);
            var now = Parameters(n);
            ComparePathParameters(o, n, old, now, findings);
            old.RemoveAll(p => p.In == ParameterLocation.Path);
            now.RemoveAll(p => p.In == ParameterLocation.Path);
            foreach (var parameter in old)
            {
                var at = Name(parameter);
                var match = now.Find(p => p.In == parameter.In && p.Name == parameter.Name)
                    ?? now.Find(p => p.In == parameter.In && string.Equals(p.Name, parameter.Name, StringComparison.OrdinalIgnoreCase));
                if (match is null)
                {
                    findings.Add(OpenApiImpact.Breaks, at, "Parameter removed", TypeOf(parameter), null,
                        "What clients send in it is ignored or refused, and code that uses it stops compiling once the client is generated again");
                    continue;
                }

                now.Remove(match);
                if (match.Name != parameter.Name && parameter.In != ParameterLocation.Header)
                {
                    findings.Add(OpenApiImpact.MayBreak, at, "Capital letters changed", parameter.Name, match.Name, "ASP.NET Core takes both, but other servers can tell them apart");
                }

                if (parameter.Required != match.Required)
                {
                    findings.Add(match.Required ? OpenApiImpact.Breaks : OpenApiImpact.Safe, at, match.Required ? "Now required" : "No longer required",
                        parameter.Required ? "required" : "optional", match.Required ? "required" : "optional",
                        match.Required ? "A client that leaves it out is refused" : "Clients don't have to change");
                }

                CompareParameter(parameter, match, at, findings);
            }

            foreach (var added in now)
            {
                findings.Add(added.Required ? OpenApiImpact.Breaks : OpenApiImpact.Safe, Name(added), added.Required ? "New required parameter" : "New parameter", null, TypeOf(added),
                    added.Required ? "Clients don't send it, so they are refused" : "Clients can leave it out");
            }
        }

        private void ComparePathParameters(Operation o, Operation n, List<IOpenApiParameter> old, List<IOpenApiParameter> now, OpenApiFindings findings)
        {
            if (old.Count(p => p.In == ParameterLocation.Path) != now.Count(p => p.In == ParameterLocation.Path))
            {
                // It moved to an address with other parameters: none of them is the other one.
                return;
            }

            // By place, not by name: /books/{id} and /books/{bookId} are the same address.
            foreach (var (from, to) in PathParameter().Matches(o.Path).Zip(PathParameter().Matches(n.Path)))
            {
                var (oldName, newName) = (from.Groups["name"].Value, to.Groups["name"].Value);
                var at = "path parameter " + oldName;
                if (oldName != newName)
                {
                    findings.Add(OpenApiImpact.MayBreak, at, "Parameter has another name", oldName, newName,
                        "The address is the same, but generators name code after it: code that uses that name stops compiling once the client is generated again");
                }

                if (old.Find(p => p.In == ParameterLocation.Path && p.Name == oldName) is { } before && now.Find(p => p.In == ParameterLocation.Path && p.Name == newName) is { } after)
                {
                    CompareParameter(before, after, at, findings);
                }
            }
        }

        private void CompareParameter(IOpenApiParameter before, IOpenApiParameter after, string at, OpenApiFindings findings)
        {
            OpenApiSchemaComparer.CompareDeprecated(before.Deprecated, after.Deprecated, at, findings);
            var (old, now) = (SchemaOf(before), SchemaOf(after));
            if (!after.Required)
            {
                OpenApiSchemaComparer.CompareDefault(old, now, at, findings);
            }

            const JsonSchemaType Lists = JsonSchemaType.Array | JsonSchemaType.Object;
            if ((OpenApiShape.Read(old).Type & OpenApiShape.Read(now).Type & Lists) != 0 && (before.Style, before.Explode) != (after.Style, after.Explode))
            {
                findings.Add(OpenApiImpact.Breaks, at, "Lists are written another way", StyleOf(before), StyleOf(after), "The API can't read the list the way clients write it");
            }

            _schemas.Compare(old, now, sent: true, at, findings);
        }

        // OpenAPI has the API ignore parameters with these names: the media types and the login say it.
        private static List<IOpenApiParameter> Parameters(Operation operation) =>
            [.. OpenApiHttpGenerator.MergeParameters(operation.Item.Parameters, operation.Description.Parameters)
                .Where(p => p.Name is { Length: > 0 } name && !(p.In == ParameterLocation.Header
                    && (name.Equals("Accept", StringComparison.OrdinalIgnoreCase) || name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) || name.Equals("Authorization", StringComparison.OrdinalIgnoreCase))))];

        private static string Name(IOpenApiParameter parameter) => $"{parameter.In.ToString()!.ToLowerInvariant()} parameter {parameter.Name}";

        private static IOpenApiSchema? SchemaOf(IOpenApiParameter parameter) => parameter.Schema ?? parameter.Content?.Values.FirstOrDefault()?.Schema;

        private static string TypeOf(IOpenApiParameter parameter) => OpenApiShape.Read(SchemaOf(parameter)).Describe();

        private static string StyleOf(IOpenApiParameter parameter) => (parameter.Style, parameter.Explode) switch
        {
            (ParameterStyle.Form, true) => "a=1&a=2",
            (ParameterStyle.Form or ParameterStyle.Simple, false) => "1,2",
            (ParameterStyle.SpaceDelimited, _) => "separated by spaces",
            (ParameterStyle.PipeDelimited, _) => "1|2",
            var (style, explode) => $"{style}{(explode ? ", one by one" : string.Empty)}",
        };

        // ------------------------------------------------------------ bodies

        private void CompareRequest(IOpenApiRequestBody? old, IOpenApiRequestBody? now, OpenApiFindings findings)
        {
            if (old is null && now is null)
            {
                return;
            }

            if (now is null)
            {
                findings.Add(OpenApiImpact.Breaks, LocationRequest, "No longer takes a body", BodyType(old!.Content), null, "What clients send is ignored or refused");
                return;
            }

            if (old is null)
            {
                findings.Add(now.Required ? OpenApiImpact.Breaks : OpenApiImpact.Safe, LocationRequest, now.Required ? "Needs a body now" : "Can take a body", null, BodyType(now.Content),
                    now.Required ? "Clients don't send one, so they are refused" : "Clients can leave it out");
                return;
            }

            if (old.Required != now.Required)
            {
                findings.Add(now.Required ? OpenApiImpact.Breaks : OpenApiImpact.Safe, LocationRequest, now.Required ? "Now required" : "No longer required",
                    old.Required ? "required" : "optional", now.Required ? "required" : "optional",
                    now.Required ? "A client that sends no body is refused" : "Clients don't have to change");
            }

            CompareContent(old.Content, now.Content, sent: true, LocationRequest, findings);
        }

        private void CompareResponses(OpenApiResponses old, OpenApiResponses now, OpenApiFindings findings)
        {
            var (oldCodes, newCodes) = (old.Keys.ToList(), now.Keys.ToList());
            foreach (var code in oldCodes.Intersect(newCodes).ToList())
            {
                CompareResponse(code, old[code], now[code], findings);
                oldCodes.Remove(code);
                newCodes.Remove(code);
            }

            foreach (var code in oldCodes)
            {
                if (!IsSuccess(code, old))
                {
                    findings.Add(OpenApiImpact.MayBreak, "response " + code, "Error no longer described", code, null,
                        "A client generated again no longer has a type for this error");
                    continue;
                }

                if (newCodes.Find(c => IsSuccess(c, now)) is { } other)
                {
                    newCodes.Remove(other);
                    findings.Add(OpenApiImpact.MayBreak, "response " + code, "Success has another code", code, other, "Clients that wait for one exact code fail");
                    CompareResponse(code, old[code], now[other], findings);
                    continue;
                }

                findings.Add(OpenApiImpact.Breaks, "response " + code, "Success code no longer returned", code, null, "Clients that count on this answer don't get it");
            }

            foreach (var code in newCodes)
            {
                var another = IsSuccess(code, now) && old.Keys.Any(c => IsSuccess(c, old));
                findings.Add(another ? OpenApiImpact.MayBreak : OpenApiImpact.Safe, "response " + code, another ? "New success code" : IsSuccess(code, now) ? "Success described" : "New error described", null,
                    BodyType(now[code].Content), another ? "Clients may not know what to do with this answer" : "Clients don't have to change");
            }
        }

        private static bool IsSuccess(string code, OpenApiResponses all) =>
            code.StartsWith('2') || (code == "default" && !all.Keys.Any(k => k.StartsWith('2')));

        private void CompareResponse(string code, IOpenApiResponse old, IOpenApiResponse now, OpenApiFindings findings)
        {
            if (old is OpenApiResponseReference { Target: null } || now is OpenApiResponseReference { Target: null })
            {
                _schemas.Unresolved.Add("response " + code);
                return;
            }

            var at = "response " + code;
            CompareContent(old.Content, now.Content, sent: false, at, findings);
            foreach (var (name, header) in old.Headers ?? new Dictionary<string, IOpenApiHeader>())
            {
                var match = now.Headers?.FirstOrDefault(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;
                if (match is null)
                {
                    findings.Add(OpenApiImpact.MayBreak, $"{at} header {name}", "Header no longer returned", OpenApiShape.Read(header.Schema).Describe(), null, "Clients that read it get nothing");
                }
                else
                {
                    _schemas.Compare(header.Schema, match.Schema, sent: false, $"{at} header {name}", findings);
                }
            }
        }

        private void CompareContent(IDictionary<string, IOpenApiMediaType>? before, IDictionary<string, IOpenApiMediaType>? after, bool sent, string at, OpenApiFindings findings)
        {
            var (old, now) = (ByType(before), ByType(after));
            if (old.Count == 0 && now.Count == 0)
            {
                return;
            }

            if (old.Count == 0)
            {
                findings.Add(OpenApiImpact.Safe, at, sent ? "Body described" : "Has a body now", null, BodyType(after), "Clients don't have to change");
                return;
            }

            if (now.Count == 0)
            {
                findings.Add(OpenApiImpact.Breaks, at, "No body anymore", BodyType(before), null, sent ? "What clients send is ignored or refused" : "Clients that read it get nothing");
                return;
            }

            var common = old.Keys.Where(now.ContainsKey).ToList();
            foreach (var type in common)
            {
                _schemas.Compare(old[type], now[type], sent, at, findings);
            }

            if (common.Count == 0)
            {
                // Everything under another name: the content can still be the same.
                _schemas.Compare(old.Values.First(), now.Values.First(), sent, at, findings);
            }

            var gone = old.Keys.Except(now.Keys).ToList();
            if (gone.Count > 0)
            {
                // Generators pick JSON when there is JSON: losing the others only matters to who chose them.
                var jsonStays = common.Exists(t => t.Contains("json", StringComparison.Ordinal));
                findings.Add(jsonStays ? OpenApiImpact.MayBreak : OpenApiImpact.Breaks, at, "Content type removed", string.Join(", ", gone), string.Join(", ", now.Keys),
                    sent ? "Clients that send it are refused" : "Clients that ask for it don't get it");
            }

            var added = now.Keys.Except(old.Keys).ToList();
            if (added.Count > 0 && common.Count > 0)
            {
                findings.Add(OpenApiImpact.Safe, at, "New content type", null, string.Join(", ", added), "Clients can keep the one they use");
            }
        }

        private static Dictionary<string, IOpenApiSchema?> ByType(IDictionary<string, IOpenApiMediaType>? content)
        {
            var types = new Dictionary<string, IOpenApiSchema?>(StringComparer.Ordinal);
            foreach (var (type, media) in content ?? new Dictionary<string, IOpenApiMediaType>())
            {
                // "application/json; charset=utf-8" is JSON, but "application/json; v=2" is another version.
                var parts = type.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(p => !p.StartsWith("charset", StringComparison.OrdinalIgnoreCase));
                types.TryAdd(string.Join("; ", parts).ToLowerInvariant(), media.Schema);
            }

            return types;
        }

        private static string? BodyType(IDictionary<string, IOpenApiMediaType>? content) =>
            content is { Count: > 0 } ? OpenApiShape.Read(content.Values.First().Schema).Describe() : null;

        // ------------------------------------------------------------ login

        private static void CompareLogin(IList<OpenApiSecurityRequirement>? before, IList<OpenApiSecurityRequirement>? after, OpenApiFindings findings)
        {
            var (old, now) = (Ways(before), Ways(after));
            var (openBefore, openAfter) = (old.Exists(w => w.Count == 0), now.Exists(w => w.Count == 0));
            if (openBefore && openAfter)
            {
                return;
            }

            // Every way to log in that worked must still be enough.
            var works = openAfter || (!openBefore && old.TrueForAll(o => now.Exists(n => n.IsSubsetOf(o))));
            var same = old.Count == now.Count && old.TrueForAll(o => now.Exists(n => n.SetEquals(o)));
            if (same)
            {
                return;
            }

            findings.Add(works ? OpenApiImpact.Safe : OpenApiImpact.Breaks, "login", works ? "Login asks for less" : openBefore ? "Asks for a login now" : "Another login",
                Text(old), Text(now), works ? "Clients that log in as before still get in" : "Clients that log in as before are refused");

            static string Text(List<HashSet<string>> ways) =>
                string.Join(" or ", ways.Select(w => w.Count == 0 ? "no login" : string.Join(" and ", w.Order(StringComparer.Ordinal))));
        }

        /// <summary>The ways to log in, each with what it needs. No login at all is a way that needs nothing.</summary>
        private static List<HashSet<string>> Ways(IList<OpenApiSecurityRequirement>? requirements)
        {
            if (requirements is not { Count: > 0 })
            {
                return [[]];
            }

            return [.. requirements.Select(r => r.SelectMany(s => s.Value is { Count: > 0 } scopes
                ? scopes.Select(scope => $"{SchemeText(s.Key)} with {scope}").Prepend(SchemeText(s.Key))
                : [SchemeText(s.Key)]).ToHashSet(StringComparer.Ordinal))];
        }

        // By what it is and not by its name in the description, which clients never see.
        private static string SchemeText(OpenApiSecuritySchemeReference scheme) => scheme.Type switch
        {
            SecuritySchemeType.Http => $"{scheme.Scheme?.ToLowerInvariant()} login",
            SecuritySchemeType.ApiKey => $"key in the {scheme.In?.ToString().ToLowerInvariant()} {scheme.Name}",
            SecuritySchemeType.OAuth2 => "OAuth 2",
            SecuritySchemeType.OpenIdConnect => "OpenID Connect",
            _ => scheme.Reference.Id ?? "unknown login",
        };
    }
}
