using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using AvaloniaEdit.Document;
using DevToolsHub.HttpFile.Core.Services.OpenApi;
using DevToolsHub.Controls;
using DevToolsHub.Controls.Syntax;
using DevToolsHub.HttpFile.UI.ViewModels;

namespace DevToolsHub.HttpFile.UI.Views;

public partial class HttpFileView : UserControl
{
    private static readonly FilePickerFileType s_httpFiles = new("HTTP request files") { Patterns = ["*.http", "*.rest"] };

    private bool _loadingEditor;
    private string? _lastOpenApiSource;
    private OpenApiSplit _lastSplit;
    private readonly SyntaxColorizer _responseColors;
    private HttpFileViewModel? _boundViewModel;

    public HttpFileView()
    {
        InitializeComponent();
        SyntaxColorizer.Attach(Editor, SyntaxLanguage.Http);
        SyntaxColorizer.Attach(RequestEditor, SyntaxLanguage.Http);
        _responseColors = SyntaxColorizer.Attach(ResponseEditor, SyntaxLanguage.None);
        Editor.Options.ConvertTabsToSpaces = false;
        Editor.Options.EnableHyperlinks = false;
        Editor.Options.EnableEmailHyperlinks = false;
        Editor.Options.HighlightCurrentLine = true;
        Editor.TextArea.TextView.Margin = new Thickness(8, 0, 0, 0);
        ResponseEditor.Options.EnableHyperlinks = false;
        RequestEditor.Options.EnableHyperlinks = false;

        // The editor takes Enter for itself: catch the send shortcuts before it does.
        Editor.AddHandler(KeyDownEvent, Editor_OnPreviewKeyDown, RoutingStrategies.Tunnel);
        Editor.TextChanged += (_, _) =>
        {
            if (!_loadingEditor && ViewModel is { } vm)
            {
                vm.EditorText = Editor.Text;
            }
        };
        Editor.TextArea.Caret.PositionChanged += (_, _) => ViewModel?.SetCaretLine(Editor.TextArea.Caret.Line - 1);
    }

    private HttpFileViewModel? ViewModel => DataContext as HttpFileViewModel;

    private TopLevel? Top => TopLevel.GetTopLevel(this);

    /// <summary>The editors hold their own documents: copy the view model's text into them when it changes.</summary>
    private void BindViewModel()
    {
        if (_boundViewModel is not null)
        {
            _boundViewModel.PropertyChanged -= ViewModel_OnPropertyChanged;
        }

        _boundViewModel = ViewModel;
        if (_boundViewModel is null)
        {
            return;
        }

        _boundViewModel.PropertyChanged += ViewModel_OnPropertyChanged;
        LoadEditor(_boundViewModel.EditorText);
        _responseColors.Language = _boundViewModel.ResponseLanguage;
        ResponseEditor.Document = new TextDocument(_boundViewModel.ResponseBody);
        RequestEditor.Document = new TextDocument(_boundViewModel.RequestText);
    }

    private void ViewModel_OnPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is not HttpFileViewModel vm)
        {
            return;
        }

        switch (e.PropertyName)
        {
            case nameof(HttpFileViewModel.EditorText) when vm.EditorText != Editor.Text:
                LoadEditor(vm.EditorText);
                break;
            case nameof(HttpFileViewModel.ResponseBody):
            case nameof(HttpFileViewModel.ResponseLanguage):
                _responseColors.Language = vm.ResponseLanguage;
                if (ResponseEditor.Text != vm.ResponseBody)
                {
                    ResponseEditor.Document = new TextDocument(vm.ResponseBody);
                }

                break;
            case nameof(HttpFileViewModel.RequestText) when RequestEditor.Text != vm.RequestText:
                RequestEditor.Document = new TextDocument(vm.RequestText);
                break;
        }
    }

    /// <summary>A new document per file, so undo doesn't reach back into the previous file.</summary>
    private void LoadEditor(string text)
    {
        _loadingEditor = true;
        try
        {
            Editor.Document = new TextDocument(text);
        }
        finally
        {
            _loadingEditor = false;
        }
    }

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (ViewModel is not { } vm)
        {
            return;
        }

        // The view model lives as long as the app; this view only while the tool is shown. Everything the
        // view hands it is taken back in OnDetachedFromVisualTree, or each visit would keep a view alive.
        BindViewModel();
        vm.PickNewFilePath = PickNewFilePathAsync;
        vm.AskOpenApiSource = AskOpenApiSourceAsync;
        await vm.InitializeAsync();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_boundViewModel is { } vm)
        {
            vm.PropertyChanged -= ViewModel_OnPropertyChanged;
            vm.PickNewFilePath = null;
            vm.AskOpenApiSource = null;
            _boundViewModel = null;
        }
    }

    private static int IndexOfLine(string? text, int line)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        var index = 0;
        for (var current = 0; current < line; current++)
        {
            var next = text.IndexOf('\n', index);
            if (next < 0)
            {
                return text.Length;
            }

            index = next + 1;
        }

        return index;
    }

    private void Request_OnTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: RequestItemViewModel item })
        {
            var start = IndexOfLine(Editor.Text, item.Block.RequestLine);
            Editor.Focus();
            Editor.TextArea.ClearSelection();
            Editor.CaretOffset = Math.Min(start, Editor.Document.TextLength);
            Editor.ScrollToLine(item.Block.RequestLine + 1);
        }
    }

    private void Editor_OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        var send = (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control)) || e.Key == Key.F5;
        if (send)
        {
            e.Handled = true;
            vm.SetCaretLine(Editor.TextArea.Caret.Line - 1);
            if (vm.SendCommand.CanExecute(null))
            {
                vm.SendCommand.Execute(null);
            }
        }
        else if (e.Key == Key.S && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            vm.SaveCommand.Execute(null);
        }
    }

    private void Request_OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ViewModel is { } vm && vm.SendCommand.CanExecute(null))
        {
            vm.SendCommand.Execute(null);
        }
    }

    private async Task<OpenApiChoice?> AskOpenApiSourceAsync()
    {
        if (Top is not Window owner)
        {
            return null;
        }

        var choice = await OpenApiDialog.AskAsync(owner, _lastOpenApiSource, _lastSplit);
        if (choice is not null)
        {
            (_lastOpenApiSource, _lastSplit) = (choice.Source, choice.Split);
        }

        return choice;
    }

    private async Task<string?> PickNewFilePathAsync(string suggestedName)
    {
        var options = new FilePickerSaveOptions
        {
            Title = "New .http file",
            SuggestedFileName = suggestedName,
            DefaultExtension = "http",
            FileTypeChoices = [s_httpFiles],
        };
        if (ViewModel?.RootFolder is { } root && Directory.Exists(root))
        {
            options.SuggestedStartLocation = await Top!.StorageProvider.TryGetFolderFromPathAsync(root);
        }

        var file = await Top!.StorageProvider.SaveFilePickerAsync(options);
        return file?.TryGetLocalPath();
    }

    private async void BrowseRoot_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        var options = new FolderPickerOpenOptions { Title = "Pick the folder with your .http files", AllowMultiple = false };
        if (!string.IsNullOrWhiteSpace(vm.RootFolder) && Directory.Exists(vm.RootFolder))
        {
            options.SuggestedStartLocation = await Top!.StorageProvider.TryGetFolderFromPathAsync(vm.RootFolder);
        }

        var folders = await Top!.StorageProvider.OpenFolderPickerAsync(options);
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
        {
            vm.RootFolder = path;
            vm.ScanCommand.Execute(null);
        }
    }

    private async void OpenFile_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        var files = await Top!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open a .http file",
            AllowMultiple = false,
            FileTypeFilter = [s_httpFiles, FilePickerFileTypes.All],
            SuggestedStartLocation = Directory.Exists(vm.RootFolder) ? await Top.StorageProvider.TryGetFolderFromPathAsync(vm.RootFolder) : null,
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
        {
            await vm.OpenPathAsync(path);
        }
    }

    private async void OpenFolder_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { FilePath: { } path } vm && Path.GetDirectoryName(path) is { } dir
                                                  && !await Top!.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(dir)))
        {
            vm.StatusMessage = $"Couldn't open {dir}.";
        }
    }

    private async void CopyCurl_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && vm.BuildCurl() is { } command)
        {
            await CopyAsync(command);
            vm.StatusMessage = "Copied the curl command (it has every value filled in, secrets too).";
        }
    }

    private async void CopyBody_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { HasResponse: true } vm)
        {
            await CopyAsync(vm.ResponseBody);
            vm.StatusMessage = "Copied the response body.";
        }
    }

    private async void SaveBody_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { LastResponseBody: { } body } vm)
        {
            return;
        }

        var file = await Top!.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save the response body",
            SuggestedFileName = "response",
        });
        if (file?.TryGetLocalPath() is not { } path)
        {
            return;
        }

        try
        {
            await File.WriteAllBytesAsync(path, body);
            vm.StatusMessage = $"Saved the body to {path}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            vm.StatusMessage = $"Couldn't save: {ex.Message}";
        }
    }

    private async Task CopyAsync(string text)
    {
        if (Top?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
        }
    }
}
