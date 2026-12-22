using Avalonia;

namespace DevToolsHub;

internal sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static int Main(string[] args)
    {
        // "DevToolsHub --run appsettings.next": hands the command to the running app and ends.
        if (args.Length == 2 && args[0] is "--run" or "-r")
        {
            return Services.GlobalShortcuts.SendCommand(args[1]);
        }

        Services.ProcessDefaults.Apply();
        try
        {
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            WriteCrashLog(ex);
            throw;
        }
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    private static void WriteCrashLog(Exception ex)
    {
        try
        {
            var path = Path.Combine(Path.GetTempPath(), "DevToolsHub-crash.log");
            File.AppendAllText(path, $"{DateTimeOffset.Now:O} {ex}{Environment.NewLine}");
        }
        catch (IOException)
        {
            // Nothing else to do.
        }
    }
}
