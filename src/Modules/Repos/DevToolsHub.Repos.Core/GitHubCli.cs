using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DevToolsHub.Repos.Core;

/// <summary>Runs the GitHub CLI; tests give a fake.</summary>
public interface IGitHubCli
{
    /// <summary>Null when gh isn't installed.</summary>
    Task<GitResult?> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken = default);
}

/// <summary>The gh on PATH, with the login it already has. The app never sees the token, and gh never stops to ask.</summary>
public sealed class GitHubCli : IGitHubCli
{
    public async Task<GitResult?> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var process = Process.Start(StartInfo(arguments));
            if (process is null)
            {
                return null;
            }

            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(timeout);
            var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
            try
            {
                await process.WaitForExitAsync(timeoutSource.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Stop(process);
                cancellationToken.ThrowIfCancellationRequested();
                return new GitResult(-1, string.Empty, string.Create(CultureInfo.InvariantCulture, $"GitHub didn't answer in {timeout.TotalSeconds:0} s."));
            }

            return new GitResult(process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
        }
        catch (Win32Exception)
        {
            return null;
        }
    }

    private static void Stop(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // It ended by itself.
        }
    }

    internal static ProcessStartInfo StartInfo(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var start = new ProcessStartInfo("gh")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["GH_PROMPT_DISABLED"] = "1";
        start.Environment["GH_NO_UPDATE_NOTIFIER"] = "1";
        start.Environment["GH_TELEMETRY"] = "0";
        start.Environment["NO_COLOR"] = "1";
        // These print the requests, or colour the JSON.
        foreach (var name in (string[])["GH_DEBUG", "DEBUG", "GH_FORCE_TTY", "CLICOLOR_FORCE"])
        {
            start.Environment.Remove(name);
        }

        return start;
    }
}

public enum GitHubProblemKind
{
    NotInstalled,
    NotSignedIn,

    /// <summary>Too many requests: GitHub answers again after a while.</summary>
    RateLimited,

    /// <summary>No answer, so nobody knows whether the request was carried out.</summary>
    NoAnswer,

    /// <summary>GitHub refused this one request.</summary>
    Refused,
}

/// <summary>Why a request to GitHub didn't work.</summary>
public sealed partial record GitHubProblem(GitHubProblemKind Kind, int Status, string Message)
{
    /// <summary>The next request would fail too.</summary>
    public bool StopsEverything => Kind is not GitHubProblemKind.Refused;

    public static GitHubProblem Of(GitResult? result)
    {
        if (result is null)
        {
            return new(GitHubProblemKind.NotInstalled, 0, "The GitHub CLI (gh) isn't installed, or isn't on PATH.");
        }

        var line = result.FirstLine;
        var match = HttpStatus().Match(result.Error);
        var status = match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        var message = HttpStatus().Replace(line.StartsWith("gh: ", StringComparison.Ordinal) ? line[4..] : line, string.Empty).Trim();
        if (result.ExitCode == 4 || status == 401)
        {
            return new(GitHubProblemKind.NotSignedIn, status, "gh isn't signed in to GitHub. Run gh auth login in a terminal.");
        }

        if (status == 429 || result.Error.Contains("rate limit", StringComparison.OrdinalIgnoreCase))
        {
            return new(GitHubProblemKind.RateLimited, status, "GitHub asked to slow down: too many requests in a short time.");
        }

        return status is 0 or >= 500
            ? new(GitHubProblemKind.NoAnswer, status, message.Length > 0 ? message : "gh failed without saying why.")
            : new(GitHubProblemKind.Refused, status, message);
    }

    [GeneratedRegex(@"\(HTTP (\d{3})\)")]
    private static partial Regex HttpStatus();
}
