using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using DevToolsHub.Toolbox.UI.ViewModels;

namespace DevToolsHub.Toolbox.UI.Views;

public partial class AppSettingsView : UserControl
{
    public AppSettingsView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private void OnPopOut(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is AppSettingsViewModel vm)
        {
            CopyCycleWindow.ShowFor(vm);
        }
    }

    private static void OnDragOver(object? sender, DragEventArgs e) =>
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        var paths = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().Where(File.Exists).ToList();
        if (paths is { Count: > 0 } && DataContext is AppSettingsViewModel vm)
        {
            await vm.OpenFilesAsync(paths);
        }
    }
}
