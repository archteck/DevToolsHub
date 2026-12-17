using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using DevToolsHub.Toolbox.UI.ViewModels;

namespace DevToolsHub.Toolbox.UI.Views;

public partial class WebConfigTransformView : UserControl
{
    public WebConfigTransformView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private static void OnDragOver(object? sender, DragEventArgs e) =>
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        if (DataContext is not WebConfigTransformViewModel vm)
        {
            return;
        }

        foreach (var path in (e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>().Where(File.Exists))
        {
            await vm.LoadFileAsync(path);
        }
    }
}
