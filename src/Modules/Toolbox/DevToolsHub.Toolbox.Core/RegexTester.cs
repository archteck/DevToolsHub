using System.Text.RegularExpressions;

namespace DevToolsHub.Toolbox.Core;

public sealed record RegexGroupValue(string Name, string Value, int Index, bool Success);

public sealed record RegexMatchInfo(int Number, int Index, int Length, string Value, IReadOnlyList<RegexGroupValue> Groups);

public sealed record RegexRun(IReadOnlyList<RegexMatchInfo> Matches, string? Replaced, string? Error, bool TimedOut)
{
    public static RegexRun Fail(string error, bool timedOut = false) => new([], null, error, timedOut);
}

public sealed record RegexFlags(bool IgnoreCase = false, bool Multiline = false, bool Singleline = false, bool IgnoreWhitespace = false, bool ExplicitCapture = false)
{
    public RegexOptions ToOptions() =>
        (IgnoreCase ? RegexOptions.IgnoreCase : 0) |
        (Multiline ? RegexOptions.Multiline : 0) |
        (Singleline ? RegexOptions.Singleline : 0) |
        (IgnoreWhitespace ? RegexOptions.IgnorePatternWhitespace : 0) |
        (ExplicitCapture ? RegexOptions.ExplicitCapture : 0);
}

/// <summary>Runs a .NET regular expression on a text, with a time limit so a bad pattern can't hang the app.</summary>
public static class RegexTester
{
    public const int MaxMatches = 1000;

    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    public static RegexRun Run(string pattern, string input, RegexFlags flags, string? replacement = null)
    {
        if (string.IsNullOrEmpty(pattern))
        {
            return new([], null, null, false);
        }

        Regex regex;
        try
        {
            regex = new Regex(pattern, flags.ToOptions(), Timeout);
        }
        catch (ArgumentException ex)
        {
            return RegexRun.Fail(ex.Message);
        }

        try
        {
            var names = regex.GetGroupNames();
            var matches = new List<RegexMatchInfo>();
            foreach (Match match in regex.Matches(input))
            {
                if (matches.Count == MaxMatches)
                {
                    break;
                }

                var groups = new List<RegexGroupValue>();
                foreach (var name in names.Skip(1))
                {
                    var group = match.Groups[name];
                    groups.Add(new RegexGroupValue(name, group.Value, group.Index, group.Success));
                }

                matches.Add(new RegexMatchInfo(matches.Count + 1, match.Index, match.Length, match.Value, groups));
            }

            var replaced = replacement is null ? null : regex.Replace(input, replacement);
            return new(matches, replaced, null, false);
        }
        catch (RegexMatchTimeoutException)
        {
            return RegexRun.Fail($"Stopped after {Timeout.TotalSeconds:0} seconds: the pattern backtracks too much on this text.", timedOut: true);
        }
    }
}
