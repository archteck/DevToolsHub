using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using DevToolsHub.Controls;
using DevToolsHub.Services;
using DevToolsHub.ViewModels;
using DevToolsHub.Views;

namespace DevToolsHub;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        FullText.Enable();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var settings = new HubSettingsStore();
            var viewModel = new MainWindowViewModel(ModuleCatalog.All, settings, new UpdateService());
            var window = new MainWindow { DataContext = viewModel };
            var trimmer = new MemoryTrimmer(window);
            viewModel.TrimMemory = () => trimmer.Trim(now: true);
            TopLevel? TopLevel() => window;
            var shortcuts = new GlobalShortcuts();
            shortcuts.StartCommandServer();
            desktop.Exit += (_, _) => shortcuts.Dispose();
            viewModel.Host = new ToolHost(settings, new DialogService(TopLevel, () => viewModel.Workspace.Folder), new ClipboardService(TopLevel), viewModel, shortcuts, viewModel.Workspace, viewModel);
            viewModel.OpenInitialTool();
            PaneSplitter.SizesChanged += (_, _) => viewModel.SavePaneSizes();
            desktop.MainWindow = window;
            _ = viewModel.CheckForAppUpdateQuietlyAsync();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
