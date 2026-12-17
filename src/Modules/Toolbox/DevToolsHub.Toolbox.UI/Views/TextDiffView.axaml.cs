using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using DevToolsHub.Toolbox.UI.ViewModels;

namespace DevToolsHub.Toolbox.UI.Views;

public partial class TextDiffView : UserControl
{
    public TextDiffView()
    {
        InitializeComponent();
        foreach (var card in new[] { OldCard, NewCard })
        {
            card.AddHandler(DragDrop.DragOverEvent, OnDragOver);
            card.AddHandler(DragDrop.DropEvent, OnDrop);
        }
    }

    private static void OnDragOver(object? sender, DragEventArgs e) =>
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        if (DataContext is not TextDiffViewModel vm)
        {
            return;
        }

        var paths = (e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>().Where(File.Exists).ToList();
        if (paths.Count >= 2)
        {
            await vm.LoadFileAsync(paths[0], changed: false);
            await vm.LoadFileAsync(paths[1], changed: true);
        }
        else if (paths.Count == 1)
        {
            await vm.LoadFileAsync(paths[0], changed: ReferenceEquals(sender, NewCard));
        }

        e.Handled = true;
    }
}
