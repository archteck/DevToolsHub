using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using DevToolsHub.Toolbox.UI.ViewModels;

namespace DevToolsHub.Toolbox.UI.Views;

public partial class AssemblyInfoView : UserControl
{
    public AssemblyInfoView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private static void OnDragOver(object? sender, DragEventArgs e) =>
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;

    private void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        var path = e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.TryGetLocalPath();
        if (path is not null && (File.Exists(path) || Directory.Exists(path)) && DataContext is AssemblyInfoViewModel vm)
        {
            _ = vm.LoadAnyAsync(path);
        }
    }
}
