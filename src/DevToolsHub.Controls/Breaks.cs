using Avalonia.Data.Converters;

namespace DevToolsHub.Controls;

/// <summary>
/// Lets a long name break where it reads well (<c>ConnectionStrings:</c>, <c>Microsoft.Extensions.</c>, <c>/api/</c>)
/// instead of in the middle of a word. For text that is only shown: the marks have no width, but they are characters.
/// </summary>
public static class Breaks
{
    private const char Mark = '\u200B';

    public static FuncValueConverter<string?, string?> AfterSeparators { get; } = new(text => Insert(text, words: false));

    /// <summary>For names in one piece (<c>AddTrackingEvents</c>, a class, a migration): breaks between their words too.</summary>
    public static FuncValueConverter<string?, string?> AtWords { get; } = new(text => Insert(text, words: true));

    internal static string? Insert(string? text, bool words)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        var result = new System.Text.StringBuilder(text.Length + 8);
        for (var i = 0; i < text.Length; i++)
        {
            result.Append(text[i]);
            if (i == 0 || i + 1 == text.Length)
            {
                continue;
            }

            var separates = text[i] is ':' or '.' or '/' or '\\' or '_' or '-' && char.IsLetterOrDigit(text[i - 1]) && char.IsLetterOrDigit(text[i + 1]);
            if (separates || (words && char.IsLower(text[i]) && char.IsUpper(text[i + 1])))
            {
                result.Append(Mark);
            }
        }

        return result.ToString();
    }
}
