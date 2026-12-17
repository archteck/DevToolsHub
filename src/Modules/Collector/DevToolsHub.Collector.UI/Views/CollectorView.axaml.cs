using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DevToolsHub.Collector.UI.ViewModels;

namespace DevToolsHub.Collector.UI.Views;

public partial class CollectorView : UserControl
{
    public CollectorView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private CollectorViewModel? ViewModel => DataContext as CollectorViewModel;

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (ViewModel is { } vm)
        {
            await vm.InitializeAsync();
        }
    }

    private async void Recent_OnOpen(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: string path } && ViewModel is { IsBusy: false } vm)
        {
            await vm.OpenRecentCommand.ExecuteAsync(path);
        }
    }

    private static void OnDragOver(object? sender, DragEventArgs e) =>
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        var path = e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.TryGetLocalPath();
        if (path is not null && ViewModel is { } vm)
        {
            await vm.HandleDroppedPathAsync(path);
        }
    }
}
