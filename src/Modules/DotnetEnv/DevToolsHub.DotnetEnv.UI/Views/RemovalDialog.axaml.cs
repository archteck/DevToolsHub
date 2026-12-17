using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using DevToolsHub.DotnetEnv.Core.Models;
using DevToolsHub.DotnetEnv.Core.Services;

namespace DevToolsHub.DotnetEnv.UI.Views;

public partial class RemovalDialog : Window
{
    // For the XAML previewer.
    public RemovalDialog() : this(new RemovalPlan([], []))
    {
    }

    public RemovalDialog(RemovalPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        InitializeComponent();
        DataContext = plan;
        if (plan.DirectCount == 0)
        {
            CancelButton.Content = "Close";
        }
    }

    private async void CopyCommand_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string command })
        {
            await CopyAsync(command);
        }
    }

    private async void CopyAll_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is RemovalPlan plan)
        {
            await CopyAsync(plan.ManualScript);
        }
    }

    private async Task CopyAsync(string text)
    {
        if (Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
        }
    }

    private void RunUninstaller_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: RemovalStep { Uninstaller: { } uninstaller } } button)
        {
            return;
        }

        var error = UninstallerLauncher.Start(uninstaller);
        if (error is null)
        {
            button.IsEnabled = false;
            button.Content = "Uninstaller started";
            ResultText.Text = "When the uninstaller finishes, press Refresh (F5) in the main window.";
        }
        else
        {
            ResultText.Text = error;
        }
    }

    private void Confirm_OnClick(object? sender, RoutedEventArgs e) => Close(true);

    private void Cancel_OnClick(object? sender, RoutedEventArgs e) => Close(false);
}
