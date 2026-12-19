using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DevToolsHub.Toolbox.Core;

public enum EscapeLanguage
{
    CSharp,
    CSharpVerbatim,
    Json,
    Sql,
    Xml,
    Regex,
    Csv,
}

/// <summary>
/// Escapes text so it can be pasted inside a string literal of a language, and back. Unescaping accepts
/// the literal with or without its quotes (and a leading @ or N).
/// </summary>
public static class StringEscaper
{
    public static IReadOnlyList<(EscapeLanguage Language, string Title)> Languages { get; } =
    [
        (EscapeLanguage.CSharp, "C# \"...\""),
        (EscapeLanguage.CSharpVerbatim, "C# @\"...\""),
        (EscapeLanguage.Json, "JSON"),
        (EscapeLanguage.Sql, "SQL N'...'"),
        (EscapeLanguage.Xml, "XML / HTML"),
        (EscapeLanguage.Regex, "Regex"),
        (EscapeLanguage.Csv, "CSV field"),
    ];

    public static TextResult Escape(EscapeLanguage language, string text, bool addQuotes = false)
    {
        var body = language switch
        {
            EscapeLanguage.CSharp => CSharp(text),
            EscapeLanguage.CSharpVerbatim => text.Replace("\"", "\"\"", StringComparison.Ordinal),
            EscapeLanguage.Json => JsonSerializer.Serialize(text, JsonPath.Compact)[1..^1],
            EscapeLanguage.Sql => text.Replace("'", "''", StringComparison.Ordinal),
            EscapeLanguage.Xml => Xml(text),
            EscapeLanguage.Regex => System.Text.RegularExpressions.Regex.Escape(text),
            EscapeLanguage.Csv => text.Replace("\"", "\"\"", StringComparison.Ordinal),
            _ => throw new ArgumentOutOfRangeException(nameof(language)),
        };

        if (!addQuotes && !(language == EscapeLanguage.Csv && NeedsCsvQuotes(text)))
        {
            return new(body);
        }

        return new(language switch
        {
            EscapeLanguage.CSharp or EscapeLanguage.Json or EscapeLanguage.Csv => "\"" + body + "\"",
            EscapeLanguage.CSharpVerbatim => "@\"" + body + "\"",
            EscapeLanguage.Sql => "N'" + body + "'",
            _ => body,
        });
    }

    public static TextResult Unescape(EscapeLanguage language, string text)
    {
        try
        {
            return language switch
            {
                EscapeLanguage.CSharp => UnescapeCSharp(Unquote(text, "\"", "\"")),
                EscapeLanguage.CSharpVerbatim => new(Unquote(Unquote(text, "@\"", "\""), "\"", "\"").Replace("\"\"", "\"", StringComparison.Ordinal)),
                EscapeLanguage.Json => new(JsonSerializer.Deserialize<string>("\"" + Unquote(text, "\"", "\"") + "\"") ?? string.Empty),
                EscapeLanguage.Sql => new(Unquote(Unquote(text, "N'", "'"), "'", "'").Replace("''", "'", StringComparison.Ordinal)),
                EscapeLanguage.Xml => new(System.Net.WebUtility.HtmlDecode(text)),
                EscapeLanguage.Regex => new(System.Text.RegularExpressions.Regex.Unescape(text)),
                EscapeLanguage.Csv => new(Unquote(text, "\"", "\"").Replace("\"\"", "\"", StringComparison.Ordinal)),
                _ => throw new ArgumentOutOfRangeException(nameof(language)),
            };
        }
        catch (JsonException ex)
        {
            return TextResult.Fail("Not a valid JSON string: " + ex.Message);
        }
        catch (ArgumentException ex)
        {
            return TextResult.Fail(ex.Message);
        }
    }

    private static string Unquote(string text, string open, string close)
    {
        var t = text.Trim();
        return t.Length >= open.Length + close.Length && t.StartsWith(open, StringComparison.Ordinal) && t.EndsWith(close, StringComparison.Ordinal)
            ? t[open.Length..^close.Length]
            : text;
    }

    private static bool NeedsCsvQuotes(string text) =>
        text.IndexOfAny([',', ';', '"', '\n', '\r']) >= 0 || text != text.Trim();

    private static string CSharp(string text)
    {
        var sb = new StringBuilder(text.Length + 8);
        foreach (var c in text)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\0': sb.Append("\\0"); break;
                case '\a': sb.Append("\\a"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\v': sb.Append("\\v"); break;
                default:
                    if (char.IsControl(c) || c is '\u2028' or '\u2029' or '\u0085')
                    {
                        sb.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(c);
                    }

                    break;
            }
        }

        return sb.ToString();
    }

    private static string Xml(string text)
    {
        var sb = new StringBuilder(text.Length + 8);
        foreach (var c in text)
        {
            sb.Append(c switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '>' => "&gt;",
                '"' => "&quot;",
                '\'' => "&apos;",
                _ when char.IsControl(c) && c is not '\n' and not '\r' and not '\t' => "&#x" + ((int)c).ToString("X", CultureInfo.InvariantCulture) + ";",
                _ => c.ToString(),
            });
        }

        return sb.ToString();
    }

    private static TextResult UnescapeCSharp(string text)
    {
        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c != '\\')
            {
                sb.Append(c);
                continue;
            }

            if (i + 1 >= text.Length)
            {
                return TextResult.Fail("The text ends with a lone \\.");
            }

            var e = text[++i];
            switch (e)
            {
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 't': sb.Append('\t'); break;
                case '0': sb.Append('\0'); break;
                case 'a': sb.Append('\a'); break;
                case 'b': sb.Append('\b'); break;
                case 'f': sb.Append('\f'); break;
                case 'v': sb.Append('\v'); break;
                case 'e': sb.Append('\u001b'); break;
                case '\\' or '"' or '\'': sb.Append(e); break;
                case 'u' or 'U' or 'x':
                {
                    var max = e == 'u' ? 4 : e == 'U' ? 8 : 4;
                    var start = i + 1;
                    var end = start;
                    while (end < text.Length && end - start < max && Uri.IsHexDigit(text[end]))
                    {
                        end++;
                    }

                    if (end == start || (e != 'x' && end - start != max))
                    {
                        return TextResult.Fail($"A broken \\{e} escape at position {i}.");
                    }

                    var code = int.Parse(text.AsSpan(start, end - start), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
                    if (code > 0x10FFFF)
                    {
                        return TextResult.Fail($"\\{e}{text[start..end]} isn't a Unicode character.");
                    }

                    sb.Append(char.ConvertFromUtf32(code));
                    i = end - 1;
                    break;
                }

                default:
                    return TextResult.Fail($"Unknown escape \\{e} at position {i}.");
            }
        }

        return new(sb.ToString());
    }
}
