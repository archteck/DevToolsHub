using Avalonia.Controls;
using DevToolsHub.Toolbox.UI.ViewModels;

namespace DevToolsHub.Toolbox.UI.Views;

/// <summary>A small window on top of the browser with the copy cycle's state and buttons.</summary>
public partial class CopyCycleWindow : Window
{
    private static CopyCycleWindow? s_open;

    public CopyCycleWindow() => InitializeComponent();

    /// <summary>
    /// Opens the window, or brings it forward. It stays while other tools are shown and closes with its tool, so
    /// it never keeps a closed tool, or the app, alive.
    /// </summary>
    internal static void ShowFor(AppSettingsViewModel vm)
    {
        if (s_open is { } open && ReferenceEquals(open.DataContext, vm))
        {
            open.Activate();
            return;
        }

        var window = new CopyCycleWindow { DataContext = vm };
        void OnToolClosed(object? sender, EventArgs e) => window.Close();
        vm.Closed += OnToolClosed;
        window.Closed += (_, _) =>
        {
            vm.Closed -= OnToolClosed;
            if (ReferenceEquals(s_open, window))
            {
                s_open = null;
            }
        };
        s_open = window;
        window.Show();
    }
}
