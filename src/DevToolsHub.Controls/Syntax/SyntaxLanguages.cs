using System.Text.RegularExpressions;

namespace DevToolsHub.Controls.Syntax;

/// <summary>Which colours a file gets, by its name.</summary>
public static partial class SyntaxLanguages
{
    public static SyntaxLanguage OfFile(string? path)
    {
        var name = Path.GetFileName(path ?? string.Empty).ToLowerInvariant();
        return name switch
        {
            ".gitignore" or ".gitattributes" or ".dockerignore" => SyntaxLanguage.Ignore,
            ".editorconfig" or ".gitconfig" or ".globalconfig" or ".gitmodules" or ".env" => SyntaxLanguage.Ini,
            _ when name.StartsWith(".env.", StringComparison.Ordinal) => SyntaxLanguage.Ini,
            _ => Path.GetExtension(name) switch
            {
                ".cs" or ".csx" => SyntaxLanguage.CSharp,
                ".json" or ".jsonc" or ".slnf" or ".webmanifest" => SyntaxLanguage.Json,
                ".xml" or ".config" or ".csproj" or ".fsproj" or ".vbproj" or ".sqlproj" or ".wixproj" or ".proj" or ".props" or ".targets"
                    or ".slnx" or ".nuspec" or ".resx" or ".xaml" or ".axaml" or ".pubxml" or ".ruleset" or ".runsettings" or ".manifest"
                    or ".svg" or ".html" or ".htm" or ".cshtml" or ".razor" or ".aspx" or ".ascx" or ".master" or ".xsd" or ".xslt" or ".edmx"
                    => SyntaxLanguage.Xml,
                ".yml" or ".yaml" => SyntaxLanguage.Yaml,
                ".sql" => SyntaxLanguage.Sql,
                ".http" or ".rest" => SyntaxLanguage.Http,
                ".ini" or ".properties" or ".toml" => SyntaxLanguage.Ini,
                _ => SyntaxLanguage.None,
            },
        };
    }

    /// <summary>By the name, or by what the text looks like when the name doesn't tell (pasted text).</summary>
    public static SyntaxLanguage Of(string? path, string? text)
    {
        if (OfFile(path) is not SyntaxLanguage.None and var known)
        {
            return known;
        }

        var start = (text ?? string.Empty).TrimStart();
        return start switch
        {
            ['{' or '[', ..] => SyntaxLanguage.Json,
            ['<', ..] => SyntaxLanguage.Xml,
            _ when SqlRegex().IsMatch(start) => SyntaxLanguage.Sql,
            _ when CSharpRegex().IsMatch(start) => SyntaxLanguage.CSharp,
            _ => SyntaxLanguage.None,
        };
    }

    [GeneratedRegex(@"^(?:select|insert\s+into|update|delete\s+from|create\s+(?:table|view|index|procedure)|alter\s+table|with|merge\s+into)\s[^;{]*?\b(?:from|set|values|table|as|on|into|add)\b", RegexOptions.IgnoreCase, 200)]
    private static partial Regex SqlRegex();

    /// <summary>A declaration or a using at the start of a line, and a line that ends as one of C# does.</summary>
    [GeneratedRegex(@"\A(?=[\s\S]*[;{}]\s*$)[\s\S]*?^\s*(?:using\s+[\w.]+;|namespace\s|(?:public|private|internal|protected|static|sealed|async|var|return|if|foreach|await)\b)", RegexOptions.Multiline, 200)]
    private static partial Regex CSharpRegex();
}
