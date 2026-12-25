using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using AvaloniaEdit.Search;
using DevToolsHub.Controls.Syntax;

namespace DevToolsHub.Controls;

/// <summary>
/// A text box for code: colours for JSON, SQL, XML, YAML and C#, find with Ctrl+F, and long texts that stay quick
/// (only the lines on screen are drawn). <see cref="Text"/> binds both ways, like a TextBox's.
/// </summary>
public partial class CodeEditor : UserControl
{
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<CodeEditor, string?>(nameof(Text), string.Empty, defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<SyntaxLanguage> LanguageProperty =
        AvaloniaProperty.Register<CodeEditor, SyntaxLanguage>(nameof(Language));

    public static readonly StyledProperty<bool> IsReadOnlyProperty = AvaloniaProperty.Register<CodeEditor, bool>(nameof(IsReadOnly));

    public static readonly StyledProperty<bool> WordWrapProperty = AvaloniaProperty.Register<CodeEditor, bool>(nameof(WordWrap));

    public static readonly StyledProperty<string?> PlaceholderTextProperty =
        AvaloniaProperty.Register<CodeEditor, string?>(nameof(PlaceholderText));

    public static readonly StyledProperty<bool> KeepTabsProperty = AvaloniaProperty.Register<CodeEditor, bool>(nameof(KeepTabs));

    private readonly SyntaxColorizer _colors;
    private bool _syncing;

    public CodeEditor()
    {
        InitializeComponent();
        _colors = SyntaxColorizer.Attach(Editor, SyntaxLanguage.None);
        Editor.Options.EnableHyperlinks = false;
        Editor.Options.EnableEmailHyperlinks = false;
        Editor.Options.ConvertTabsToSpaces = true;
        Editor.Options.IndentationSize = 2;
        SearchPanel.Install(Editor);
        Editor.TextChanged += (_, _) => OnEditorTextChanged();

        // Ctrl+Tab leaves the editor (Tab itself indents), so the keys never get stuck in it.
        Editor.AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        Editor.TextArea.GotFocus += (_, _) => Frame.Bind(Border.BorderBrushProperty, Frame.GetResourceObservable("InputFocusBrush"));
        Editor.TextArea.LostFocus += (_, _) => Frame.Bind(Border.BorderBrushProperty, Frame.GetResourceObservable("InputBorderBrush"));
    }

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public SyntaxLanguage Language
    {
        get => GetValue(LanguageProperty);
        set => SetValue(LanguageProperty, value);
    }

    public bool IsReadOnly
    {
        get => GetValue(IsReadOnlyProperty);
        set => SetValue(IsReadOnlyProperty, value);
    }

    public bool WordWrap
    {
        get => GetValue(WordWrapProperty);
        set => SetValue(WordWrapProperty, value);
    }

    public string? PlaceholderText
    {
        get => GetValue(PlaceholderTextProperty);
        set => SetValue(PlaceholderTextProperty, value);
    }

    /// <summary>Tabs stay tabs when typed or pasted, for text where they separate cells; otherwise they become spaces.</summary>
    public bool KeepTabs
    {
        get => GetValue(KeepTabsProperty);
        set => SetValue(KeepTabsProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);
        if (Editor is null)
        {
            return;
        }

        if (change.Property == TextProperty)
        {
            var text = Text ?? string.Empty;
            if (!_syncing && Editor.Text != text)
            {
                _syncing = true;
                Editor.Text = text;
                Editor.ScrollToHome();
                _syncing = false;
            }

            Hint.IsVisible = text.Length == 0;
        }
        else if (change.Property == LanguageProperty)
        {
            _colors.Language = Language;
        }
        else if (change.Property == IsReadOnlyProperty)
        {
            Editor.IsReadOnly = IsReadOnly;
        }
        else if (change.Property == WordWrapProperty)
        {
            Editor.WordWrap = WordWrap;
        }
        else if (change.Property == KeepTabsProperty)
        {
            Editor.Options.ConvertTabsToSpaces = !KeepTabs;
        }
        else if (change.Property == PlaceholderTextProperty)
        {
            Hint.Text = PlaceholderText;
        }
    }

    private void OnEditorTextChanged()
    {
        if (_syncing)
        {
            return;
        }

        _syncing = true;
        SetCurrentValue(TextProperty, Editor.Text);
        _syncing = false;
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Tab && (IsReadOnly || e.KeyModifiers.HasFlag(KeyModifiers.Control)))
        {
            // Given to the window as if it was pressed outside the editor, which would take it to indent.
            RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = KeyDownEvent,
                Source = this,
                Key = Key.Tab,
                KeyModifiers = e.KeyModifiers & KeyModifiers.Shift,
            });
            e.Handled = true;
        }
    }
}
