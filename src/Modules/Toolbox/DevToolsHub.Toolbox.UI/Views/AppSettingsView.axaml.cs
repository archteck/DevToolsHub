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

    private CopyCycleWindow? _popOut;

    private void OnPopOut(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_popOut is not null)
        {
            _popOut.Activate();
            return;
        }

        _popOut = new CopyCycleWindow { DataContext = DataContext };
        _popOut.Closed += (_, _) => _popOut = null;
        _popOut.Show();
    }

    private static void OnDragOver(object? sender, DragEventArgs e) =>
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        var path = e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.TryGetLocalPath();
        if (path is not null && File.Exists(path) && DataContext is AppSettingsViewModel vm)
        {
            await vm.LoadBaseAsync(path);
        }
    }
}
