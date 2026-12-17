using System.Text;

namespace DevToolsHub.EfMigrations.Core.Services;

/// <summary>A <c>dotnet</c> command line, ready to run, with secrets kept out of what is shown.</summary>
/// <param name="Title">What the command does, for the log ("Update database").</param>
/// <param name="Arguments">Arguments after <c>dotnet</c>.</param>
/// <param name="WorkingDirectory">Where to run it (local tool manifests are looked up from here).</param>
/// <param name="Environment">Extra environment variables for the process.</param>
/// <param name="MaskedArguments">Indexes in <paramref name="Arguments"/> shown as *** (connection strings).</param>
public sealed record EfCommand(
    string Title,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    IReadOnlyDictionary<string, string> Environment,
    IReadOnlySet<int> MaskedArguments)
{
    /// <summary>The command line as it can be typed in a terminal, with masked values replaced.</summary>
    public string DisplayText
    {
        get
        {
            var sb = new StringBuilder("dotnet");
            for (var i = 0; i < Arguments.Count; i++)
            {
                sb.Append(' ').Append(MaskedArguments.Contains(i) ? "\"***\"" : Quote(Arguments[i]));
            }

            return sb.ToString();
        }
    }

    internal static string Quote(string arg) =>
        arg.Length > 0 && arg.All(c => char.IsLetterOrDigit(c) || "-_./\\:=@+,".Contains(c, StringComparison.Ordinal))
            ? arg
            : "\"" + arg.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
}
