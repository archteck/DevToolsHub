using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DevToolsHub.Kiota.UI.Services;
using DevToolsHub.Kiota.UI.ViewModels;

namespace DevToolsHub.Kiota.UI.Views;

public partial class KiotaView : UserControl
{
    public KiotaView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private KiotaViewModel? ViewModel => DataContext as KiotaViewModel;

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (ViewModel is not { } vm)
        {
            return;
        }

        vm.PropertyChanged -= OnViewModelPropertyChanged;
        vm.PropertyChanged += OnViewModelPropertyChanged;
        if (vm.Ui is HubUiService ui)
        {
            ui.Owner = () => TopLevel.GetTopLevel(this) as Window;
        }

        await vm.InitializeAsync();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (ViewModel is { } vm)
        {
            vm.PropertyChanged -= OnViewModelPropertyChanged;
            if (vm.Ui is HubUiService ui)
            {
                ui.Owner = null;
            }
        }
    }

    // Keep the end of the log in view while kiota writes to it.
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(KiotaViewModel.LogLines))
        {
            Dispatcher.UIThread.Post(() => LogScrollViewer.ScrollToEnd(), DispatcherPriority.Background);
        }
    }

    private static void OnDragOver(object? sender, DragEventArgs e) =>
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;

    private void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        var path = e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.TryGetLocalPath();
        if (path is not null && ViewModel is { } vm)
        {
            vm.HandleDroppedPath(path);
        }
    }
}
