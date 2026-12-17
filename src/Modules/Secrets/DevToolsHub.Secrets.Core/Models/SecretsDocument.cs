namespace DevToolsHub.Secrets.Core.Models;

/// <summary>A secrets.json as configuration sees it: flat "Section:Key" names with string values.</summary>
/// <param name="Path">Full path of the secrets.json.</param>
/// <param name="Exists">False when the file isn't there yet (a store with no secrets).</param>
/// <param name="Entries">Keys in file order. Keys are case-insensitive, as in configuration.</param>
/// <param name="ContentHash">Hash of the bytes read, to notice changes made by someone else before saving.</param>
/// <param name="Warnings">Things the file holds that the flat view can't keep, or why it couldn't be read.</param>
/// <param name="ParseError">Set when the file isn't valid JSON: the app then refuses to overwrite it.</param>
public sealed record SecretsDocument(
    string Path,
    bool Exists,
    IReadOnlyList<KeyValuePair<string, string>> Entries,
    string? ContentHash,
    IReadOnlyList<string> Warnings,
    string? ParseError = null);
