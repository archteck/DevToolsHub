namespace DevToolsHub.Secrets.Core.Services;

/// <summary>
/// Where .NET keeps user secrets, with the same rules as Microsoft.Extensions.Configuration.UserSecrets:
/// %APPDATA%\Microsoft\UserSecrets\&lt;id&gt;\secrets.json when APPDATA is set (Windows), otherwise
/// ~/.microsoft/usersecrets/&lt;id&gt;/secrets.json.
/// </summary>
public sealed class UserSecretsPaths
{
    public const string FileName = "secrets.json";

    public UserSecretsPaths(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = Path.GetFullPath(root);
    }

    /// <summary>The folder that holds one sub-folder per UserSecretsId.</summary>
    public string Root { get; }

    public static UserSecretsPaths ForCurrentUser() => new(ResolveRoot(Environment.GetEnvironmentVariable));

    public static string ResolveRoot(Func<string, string?> getEnv)
    {
        ArgumentNullException.ThrowIfNull(getEnv);
        var appData = getEnv("APPDATA");
        if (!string.IsNullOrEmpty(appData))
        {
            return Path.Combine(appData, "Microsoft", "UserSecrets");
        }

        var home = getEnv("HOME");
        if (string.IsNullOrEmpty(home))
        {
            home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        if (string.IsNullOrEmpty(home))
        {
            home = getEnv("DOTNET_USER_SECRETS_FALLBACK_DIR");
        }

        if (string.IsNullOrEmpty(home))
        {
            throw new InvalidOperationException("Could not find the user secrets folder: neither APPDATA nor HOME is set.");
        }

        return Path.Combine(home, ".microsoft", "usersecrets");
    }

    /// <summary>A UserSecretsId must be usable as one folder name.</summary>
    public static bool IsValidId(string? id) =>
        !string.IsNullOrWhiteSpace(id)
        && id.Trim() == id
        && id is not "." and not ".."
        && id.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|', '\0']) < 0
        && id.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    public string GetStoreFolder(string userSecretsId)
    {
        if (!IsValidId(userSecretsId))
        {
            throw new ArgumentException($"'{userSecretsId}' is not a valid UserSecretsId.", nameof(userSecretsId));
        }

        return Path.Combine(Root, userSecretsId);
    }

    public string GetSecretsPath(string userSecretsId) => Path.Combine(GetStoreFolder(userSecretsId), FileName);

    /// <summary>The ids of every folder under the root, whether or not it has a secrets.json yet.</summary>
    public IReadOnlyList<string> ListStoreIds()
    {
        if (!Directory.Exists(Root))
        {
            return [];
        }

        try
        {
            return Directory.EnumerateDirectories(Root)
                .Select(Path.GetFileName)
                .OfType<string>()
                .Where(IsValidId)
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
