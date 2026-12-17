using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using DevToolsHub.Toolbox.UI.ViewModels;

namespace DevToolsHub.Toolbox.UI.Views;

public partial class RegexView : UserControl
{
    private RegexViewModel? _vm;

    public RegexView() => InitializeComponent();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnViewModelChanged;
        }

        _vm = DataContext as RegexViewModel;
        if (_vm is not null)
        {
            _vm.PropertyChanged += OnViewModelChanged;
            Render();
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RegexViewModel.Segments) or nameof(RegexViewModel.Replaced) or nameof(RegexViewModel.UseReplacement))
        {
            Render();
        }
    }

    // The text with the matches highlighted, or the replaced text.
    private void Render()
    {
        if (_vm is null)
        {
            return;
        }

        var inlines = new InlineCollection();
        if (_vm.UseReplacement)
        {
            inlines.Add(new Run(_vm.Replaced));
        }
        else
        {
            var highlight = this.TryFindResource("AccentSoftBrush", ActualThemeVariant, out var brush) ? brush as IBrush : Brushes.Yellow;
            var accentText = this.TryFindResource("AccentTextBrush", ActualThemeVariant, out var fg) ? fg as IBrush : null;
            foreach (var segment in _vm.Segments)
            {
                inlines.Add(segment.IsMatch
                    ? new Run(segment.Text) { Background = highlight, Foreground = accentText, FontWeight = FontWeight.SemiBold }
                    : new Run(segment.Text));
            }
        }

        Highlighted.Inlines = inlines;
    }
}
