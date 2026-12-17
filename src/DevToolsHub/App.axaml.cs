using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using DevToolsHub.Services;
using DevToolsHub.ViewModels;
using DevToolsHub.Views;

namespace DevToolsHub;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var settings = new HubSettingsStore();
            var viewModel = new MainWindowViewModel(ModuleCatalog.All, settings, new UpdateService());
            var window = new MainWindow { DataContext = viewModel };
            TopLevel? TopLevel() => window;
            viewModel.Host = new ToolHost(settings, new DialogService(TopLevel), new ClipboardService(TopLevel), viewModel);
            viewModel.OpenInitialTool();
            desktop.MainWindow = window;
            _ = viewModel.CheckForAppUpdateQuietlyAsync();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
