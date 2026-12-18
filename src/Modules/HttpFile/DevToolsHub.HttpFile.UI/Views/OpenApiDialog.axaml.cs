using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DevToolsHub.HttpFile.Core.Services.OpenApi;
using DevToolsHub.HttpFile.UI.ViewModels;

namespace DevToolsHub.HttpFile.UI.Views;

/// <summary>Asks for the path or URL of an OpenAPI description and how to split it. Returns null when cancelled.</summary>
public partial class OpenApiDialog : Window
{
    private static readonly FilePickerFileType s_descriptions = new("OpenAPI descriptions") { Patterns = ["*.json", "*.yaml", "*.yml"] };

    public OpenApiDialog()
    {
        InitializeComponent();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close(null);
            }
        };
        Opened += (_, _) => SourceBox.Focus();
    }

    public static Task<OpenApiChoice?> AskAsync(Window owner, string? initial, OpenApiSplit split = OpenApiSplit.OneFile)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var dialog = new OpenApiDialog();
        dialog.SourceBox.Text = initial;
        dialog.ByTag.IsChecked = split == OpenApiSplit.ByTag;
        dialog.ByOperation.IsChecked = split == OpenApiSplit.ByOperation;
        dialog.OneFile.IsChecked = split == OpenApiSplit.OneFile;
        return dialog.ShowDialog<OpenApiChoice?>(owner);
    }

    private async void Browse_OnClick(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Pick an OpenAPI description",
            AllowMultiple = false,
            FileTypeFilter = [s_descriptions, FilePickerFileTypes.All],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
        {
            SourceBox.Text = path;
        }
    }

    private void Create_OnClick(object? sender, RoutedEventArgs e)
    {
        var source = SourceBox.Text?.Trim();
        if (!string.IsNullOrEmpty(source))
        {
            var split = ByTag.IsChecked == true ? OpenApiSplit.ByTag : ByOperation.IsChecked == true ? OpenApiSplit.ByOperation : OpenApiSplit.OneFile;
            Close(new OpenApiChoice(source, split));
        }
    }

    private void Cancel_OnClick(object? sender, RoutedEventArgs e) => Close(null);
}
