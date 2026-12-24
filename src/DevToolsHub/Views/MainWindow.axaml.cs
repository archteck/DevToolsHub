using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DevToolsHub.Services;
using DevToolsHub.ViewModels;

namespace DevToolsHub.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        SearchBox.KeyDown += SearchBox_OnKeyDown;
        SearchButton.Click += (_, _) => StartSearch();
        SizeChanged += (_, e) => FollowWidth(e.NewSize.Width);
        DataContextChanged += (_, _) => FollowWidth(Width);
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(DragDrop.DragEnterEvent, OnDragEnter);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => DropOverlay.IsVisible = false);
        AddHandler(DragDrop.DragOverEvent, OnDragOver, RoutingStrategies.Bubble, handledEventsToo: true);

        // Tools with drop zones of their own handle the drop first; only what they leave comes here.
        AddHandler(DragDrop.DropEvent, OnDrop, RoutingStrategies.Bubble, handledEventsToo: true);

        // The open tool is always in view in the side bar: at start, and when opened from Recent or paste anything.
        ToolList.SelectionChanged += (_, _) => ScrollToSelected();
    }

    /// <summary>Narrower than this, the side bar shows only its icons so the tool keeps its room.</summary>
    private const double NarrowWidth = 1200;

    private void FollowWidth(double width)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            vm.IsNarrow = width < NarrowWidth;
        }
    }

    private void StartSearch()
    {
        (DataContext as MainWindowViewModel)?.OpenSearch();

        // After the side bar has opened: a hidden box can't take the focus.
        Dispatcher.UIThread.Post(() =>
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        }, DispatcherPriority.Loaded);
    }

    private void ScrollToSelected()
    {
        if (ToolList.SelectedItem is not { } item)
        {
            return;
        }

        // Once now, and once more after the side bar has settled (Recent and the workspace change its height).
        Dispatcher.UIThread.Post(() => ToolList.ScrollIntoView(item), DispatcherPriority.Loaded);
        DispatcherTimer.RunOnce(() =>
        {
            if (ReferenceEquals(ToolList.SelectedItem, item) && ToolList.ContainerFromItem(item) is { } row)
            {
                // With the rows around it, so it never sits half hidden at the edge.
                row.BringIntoView(new Rect(row.Bounds.Size).Inflate(new Thickness(0, 30)));
            }
        }, TimeSpan.FromMilliseconds(250));
    }

    /// <summary>Ctrl+Shift+V works even with the focus in a text box (which would paste plain text).</summary>
    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.V && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift)
            && DataContext is MainWindowViewModel vm)
        {
            vm.PasteAnythingCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnDragEnter(object? sender, DragEventArgs e) =>
        DropOverlay.IsVisible = e.DataTransfer.Contains(DataFormat.File);

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        DropOverlay.IsVisible = e.DataTransfer.Contains(DataFormat.File);
        if (!e.Handled)
        {
            e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
        }
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        DropOverlay.IsVisible = false;
        if (e.Handled || DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        var paths = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (paths is { Count: > 0 })
        {
            e.Handled = true;
            vm.OpenFiles(paths);
        }
    }

    private bool _closeConfirmed;

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnClosing(e);
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        if (!_closeConfirmed)
        {
            e.Cancel = true;
            if (await vm.CanCloseAsync())
            {
                _closeConfirmed = true;
                Close();
            }

            return;
        }

        vm.SavePlacement(new WindowPlacement
        {
            Width = _normalSize.Width,
            Height = _normalSize.Height,
            Left = _normalPosition.X,
            Top = _normalPosition.Y,
            Maximized = WindowState == WindowState.Maximized,
        });
        vm.CloseTools();
    }

    private Size _normalSize;
    private PixelPoint _normalPosition;

    /// <summary>Opens where it was closed, if that place is still on a screen.</summary>
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _normalSize = ClientSize;
        _normalPosition = Position;
        if (DataContext is MainWindowViewModel { SavedPlacement: { Width: >= 600, Height: >= 400 } placement })
        {
            Width = placement.Width;
            Height = placement.Height;
            var place = new PixelPoint(placement.Left, placement.Top);
            if (Screens.ScreenFromPoint(place + new PixelPoint(40, 40)) is not null)
            {
                Position = place;
            }

            if (placement.Maximized)
            {
                WindowState = WindowState.Maximized;
            }
        }

        ScrollToSelected();
        PositionChanged += (_, _) => Remember();
        SizeChanged += (_, _) => Remember();
    }

    // Size and place while the window is normal, so a maximised window comes back to them.
    private void Remember()
    {
        if (WindowState == WindowState.Normal)
        {
            _normalSize = ClientSize;
            _normalPosition = Position;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Key == Key.K && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            StartSearch();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.B && e.KeyModifiers == KeyModifiers.Control && DataContext is MainWindowViewModel shell)
        {
            shell.ToggleSideBarCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.W && e.KeyModifiers == KeyModifiers.Control && DataContext is MainWindowViewModel { HasCurrentTool: true } vm)
        {
            vm.CloseToolCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Left && e.KeyModifiers == KeyModifiers.Alt && DataContext is MainWindowViewModel { CameFromSolution: true } opened)
        {
            opened.GoSolutionCommand.Execute(null);
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    private void SearchBox_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            vm.OpenFirstResult();
            e.Handled = true;
        }
        else if (e.Key == Key.Down && ToolList.ItemCount > 0)
        {
            ToolList.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            vm.CloseSearch();
            e.Handled = true;
        }
    }
}
