using Avalonia.Controls;
using Avalonia.Input;

namespace DevToolsHub.Views;

/// <summary>A small modal question with a few buttons. Returns the index of the button pressed, or -1.</summary>
public partial class ChoiceDialog : Window
{
    // For the XAML previewer.
    public ChoiceDialog() : this("DevToolsHub", "Question?", ["OK"], 0, 0)
    {
    }

    public ChoiceDialog(string title, string message, IReadOnlyList<string> buttons, int defaultIndex, int accentIndex)
    {
        ArgumentNullException.ThrowIfNull(buttons);
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;
        for (var i = 0; i < buttons.Count; i++)
        {
            var index = i;
            var button = new Button { Content = buttons[i], MinWidth = 90, HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center };
            if (i == accentIndex)
            {
                button.Classes.Add("accent");
            }

            if (i == defaultIndex)
            {
                button.IsDefault = true;
            }

            button.Click += (_, _) => Close(index);
            Buttons.Children.Add(button);
        }

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close(-1);
            }
        };
    }
}
