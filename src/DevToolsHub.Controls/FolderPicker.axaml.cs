using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Threading;

namespace DevToolsHub.Controls;

/// <summary>The folder a tool scans, as one button: a click opens its path, to type, paste or browse.</summary>
public partial class FolderPicker : UserControl
{
    public static readonly StyledProperty<string?> FolderProperty =
        AvaloniaProperty.Register<FolderPicker, string?>(nameof(Folder), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<ICommand?> BrowseCommandProperty = AvaloniaProperty.Register<FolderPicker, ICommand?>(nameof(BrowseCommand));

    public static readonly StyledProperty<ICommand?> ScanCommandProperty = AvaloniaProperty.Register<FolderPicker, ICommand?>(nameof(ScanCommand));

    public static readonly StyledProperty<ICommand?> CloseCommandProperty = AvaloniaProperty.Register<FolderPicker, ICommand?>(nameof(CloseCommand));

    public static readonly DirectProperty<FolderPicker, string> FolderNameProperty =
        AvaloniaProperty.RegisterDirect<FolderPicker, string>(nameof(FolderName), p => p.FolderName);

    public static readonly DirectProperty<FolderPicker, string> TipProperty =
        AvaloniaProperty.RegisterDirect<FolderPicker, string>(nameof(Tip), p => p.Tip);

    private string _folderName = NameOf(null);
    private string _tip = TipOf(null);

    public FolderPicker()
    {
        InitializeComponent();
        BrowseButton.Click += (_, _) => Run(BrowseCommand);
        UseButton.Click += (_, _) => Run(ScanCommand);
        CloseButton.Click += (_, _) => Run(CloseCommand);
        PathBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                Run(ScanCommand);
            }
        };
        Opener.Flyout!.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            PathBox.Focus();
            PathBox.SelectAll();
        });
    }

    public string? Folder
    {
        get => GetValue(FolderProperty);
        set => SetValue(FolderProperty, value);
    }

    public ICommand? BrowseCommand
    {
        get => GetValue(BrowseCommandProperty);
        set => SetValue(BrowseCommandProperty, value);
    }

    public ICommand? ScanCommand
    {
        get => GetValue(ScanCommandProperty);
        set => SetValue(ScanCommandProperty, value);
    }

    /// <summary>Optional: forgets the folder.</summary>
    public ICommand? CloseCommand
    {
        get => GetValue(CloseCommandProperty);
        set => SetValue(CloseCommandProperty, value);
    }

    /// <summary>The folder's own name, which is what fits on the button.</summary>
    public string FolderName
    {
        get => _folderName;
        private set => SetAndRaise(FolderNameProperty, ref _folderName, value);
    }

    public string Tip
    {
        get => _tip;
        private set => SetAndRaise(TipProperty, ref _tip, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);
        if (change.Property == FolderProperty)
        {
            FolderName = NameOf(Folder);
            Tip = TipOf(Folder);
        }
    }

    internal static string NameOf(string? folder)
    {
        var path = folder?.Trim().Trim('"');
        if (string.IsNullOrEmpty(path))
        {
            return "Choose a folder...";
        }

        return Path.GetFileName(path.TrimEnd('/', '\\')) is { Length: > 0 } name ? name : path;
    }

    private static string TipOf(string? folder) =>
        string.IsNullOrWhiteSpace(folder) ? "The folder that holds your repositories" : $"{folder}\nClick to change it";

    private void Run(ICommand? command)
    {
        Opener.Flyout?.Hide();
        if (command?.CanExecute(null) == true)
        {
            command.Execute(null);
        }
    }
}
