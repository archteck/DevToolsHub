namespace DevToolsHub.Services;

/// <summary>
/// What every program the app starts (dotnet, dotnet ef, Kiota, test runs, git) gets from it. Set once on the app's
/// own process, so a tool can't forget it.
/// </summary>
public static class ProcessDefaults
{
    /// <summary>The switches the .NET tools document to send no usage data.</summary>
    public static readonly IReadOnlyList<string> TelemetryOptOuts =
    [
        "DOTNET_CLI_TELEMETRY_OPTOUT",
        "TESTINGPLATFORM_TELEMETRY_OPTOUT",
        "KIOTA_CLI_TELEMETRY_OPTOUT",
        "AVALONIA_TELEMETRY_OPTOUT",
    ];

    public static void Apply()
    {
        foreach (var name in TelemetryOptOuts)
        {
            Environment.SetEnvironmentVariable(name, "1");
        }

        // On a new Linux account these may not exist yet, and .NET then gives an empty path: settings, logs and
        // downloads would go to the current folder.
        _ = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create);
        _ = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);

        // The system looks for "git" or "dotnet" in the current folder before PATH: started from a terminal inside a
        // repository, that would run a git.exe the repository brought along.
        Environment.CurrentDirectory = AppContext.BaseDirectory;
    }
}
