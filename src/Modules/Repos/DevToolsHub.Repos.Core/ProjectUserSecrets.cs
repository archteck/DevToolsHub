using DevToolsHub.Secrets.Core.Services;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Repos.Core;

/// <summary>A setting the code reads that only the user secrets of this machine have. Never its value.</summary>
/// <param name="IsSure">False when the code has its own default, or adds a source of settings that isn't read here.</param>
public sealed record ForgottenSetting(string Key, SettingRead Read, bool IsSure);

/// <param name="Forgotten">What no appsettings file has.</param>
/// <param name="Error">Why it couldn't be checked.</param>
public sealed record ForgottenSettings(IReadOnlyList<ForgottenSetting> Forgotten, string? Error = null);

/// <summary>The user secrets of a project on this machine. The values stay in memory, for the one who asks to see them.</summary>
/// <param name="Error">Why there are none, when there should be.</param>
public sealed record ProjectUserSecrets(IReadOnlyList<SettingEntry> Entries, string? Error = null)
{
    /// <param name="secretsRoot">The folder of the user secrets of the current user.</param>
    public static ProjectUserSecrets Read(string project, string? secretsRoot)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (secretsRoot is null || ProjectScanner.Read(project) is not { HasUsableId: true, UserSecretsId: { } id })
        {
            return new([]);
        }

        try
        {
            var path = new UserSecretsPaths(secretsRoot).GetSecretsPath(id);
            if (!File.Exists(path))
            {
                return new([]);
            }

            var read = SettingsFlattener.Flatten(File.ReadAllText(path));
            return new(read.Entries, read.Success ? null : "The user secrets aren't valid JSON: " + read.Error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new([], "Couldn't read the user secrets: " + ex.Message);
        }
    }

    /// <summary>
    /// Whether the code surely reads a key and no JSON file it adds by name has it. For the keys no appsettings file has.
    /// </summary>
    public static Func<string, bool> IsRead(string project, CodeSettings code)
    {
        ArgumentNullException.ThrowIfNull(code);
        var elsewhere = new Lazy<List<string>>(() => OtherKeys(Path.GetDirectoryName(project)!, code));
        return key => code.Of(key).Use == SettingUse.Read && SettingsMatrix.NotInFiles([key], elsewhere.Value).Count > 0;
    }

    private static List<string> OtherKeys(string folder, CodeSettings code)
    {
        var keys = new List<string>();
        foreach (var file in code.OtherFiles)
        {
            try
            {
                keys.AddRange(SettingsFlattener.Flatten(File.ReadAllText(Path.Combine(folder, file))).Entries.Select(e => e.Key));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Optional, or written when the app is built: it has nothing to say.
            }
        }

        return keys;
    }

    /// <summary>The settings a project reads that are in its user secrets and in none of its appsettings files. Null when it has nothing to compare.</summary>
    public static ForgottenSettings? Check(string project, string? secretsRoot, CancellationToken cancellationToken = default)
    {
        var secrets = Read(project, secretsRoot);
        var baseFile = SettingsFileOf(project);
        if (!File.Exists(baseFile) || (secrets.Entries.Count == 0 && secrets.Error is null))
        {
            return null;
        }

        if (secrets.Error is not null)
        {
            return new([], secrets.Error);
        }

        try
        {
            var inFiles = new List<string>();
            foreach (var file in SettingsComparer.EnvironmentFilesNextTo(baseFile).Prepend(baseFile))
            {
                var read = SettingsFlattener.Flatten(File.ReadAllText(file));
                if (!read.Success)
                {
                    return new([], $"{Path.GetFileName(file)} isn't valid JSON: {read.Error}");
                }

                inFiles.AddRange(read.Entries.Select(e => e.Key));
            }

            // Reading the code takes the longest, and most of the times there is nothing to look for.
            var left = SettingsMatrix.NotInFiles(secrets.Entries.Select(e => e.Key), inFiles);
            if (left.Count == 0)
            {
                return new([]);
            }

            if (CodeSettings.Scan(project, cancellationToken) is not { } code)
            {
                return new([], "An old-style .NET Framework project: its code isn't read.");
            }

            return new([.. left.Where(IsRead(project, code)).Select(k => (Key: k, Read: code.Of(k).Reads.MaxBy(r => r.Need)!))
                .Select(s => new ForgottenSetting(s.Key, s.Read, s.Read.Need != SettingNeed.Optional && !code.HasOtherSources))]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new([], "Couldn't read the files: " + ex.Message);
        }
    }

    /// <summary>The appsettings.json of a project, there or not.</summary>
    public static string SettingsFileOf(string project) => Path.Combine(Path.GetDirectoryName(project)!, "appsettings.json");
}
