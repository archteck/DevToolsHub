using Avalonia.Controls;
using Avalonia.Controls.Templates;

namespace DevToolsHub;

/// <summary>Shows <c>Some.Namespace.XxxViewModel</c> with <c>Some.Namespace.XxxView</c> from the same assembly.</summary>
public class ViewLocator : IDataTemplate
{
    public Control? Build(object? param)
    {
        if (param is null)
        {
            return null;
        }

        var type = param.GetType();
        var name = type.FullName!.Replace("ViewModels.", "Views.", StringComparison.Ordinal)
            .Replace("ViewModel", "View", StringComparison.Ordinal);
        var viewType = type.Assembly.GetType(name);
        return viewType is not null
            ? (Control)Activator.CreateInstance(viewType)!
            : new TextBlock { Text = "View not found: " + name };
    }

    public bool Match(object? data) => data?.GetType().Name.EndsWith("ViewModel", StringComparison.Ordinal) == true
        && data.GetType().Assembly != typeof(ViewLocator).Assembly;
}
