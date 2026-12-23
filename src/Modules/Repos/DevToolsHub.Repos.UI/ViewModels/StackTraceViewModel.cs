using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;
using DevToolsHub.Toolbox.Core;
using DevToolsHub.Toolbox.UI.ViewModels;

namespace DevToolsHub.Repos.UI.ViewModels;

public sealed class StackTraceToolSettings
{
    /// <summary>The editor picked to open the lines in, by name.</summary>
    public string? Editor { get; set; }
}

[JsonSerializable(typeof(StackTraceToolSettings))]
internal sealed partial class StackTraceJsonContext : JsonSerializerContext;

/// <summary>A row of the result: an exception's title, or a call.</summary>
public abstract class TraceRowViewModel;

public sealed class TraceTitleViewModel(TraceError error, bool isInner, int times = 1) : TraceRowViewModel
{
    public string TimesText { get; } = times > 1 ? $"{times:N0} times" : string.Empty;

    public bool IsRepeated { get; } = times > 1;

    public string Lead { get; } = isInner ? "Caused by" : string.Empty;

    public bool IsInner { get; } = isInner;

    public string Type { get; } = error.ShortType;

    public string FullType { get; } = error.Type;

    public string Message { get; } = error.Message;
}

public sealed partial class TraceFrameViewModel(TraceFrame frame) : TraceRowViewModel, System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public TraceFrame Frame { get; } = frame;

    public string Call => Frame.Call;

    public bool IsMine => !Frame.IsFramework;

    public string Raw => Frame.Raw;

    /// <summary>The file in the workspace, once looked for.</summary>
    public string? LocalPath { get; private set; }

    public bool CanOpen => LocalPath is not null;

    public string PlaceText => Frame.File is { } file ? $"{StackTraceParser.FileName(file)}:{Frame.Line}"
        : LocalPath is { } path ? Path.GetFileName(path) : string.Empty;

    public string PlaceTip => LocalPath is { } path ? $"Open {path}"
        : Frame.File is { } file ? $"{file}\nNot found in the workspace (or more than one file fits)." : string.Empty;

    public void SetLocalPath(string? path)
    {
        LocalPath = path;
        foreach (var name in (string[])[nameof(LocalPath), nameof(CanOpen), nameof(PlaceText), nameof(PlaceTip)])
        {
            PropertyChanged?.Invoke(this, new(name));
        }
    }
}

/// <summary>A pasted .NET exception, readable: the calls that matter, each opening its file in the workspace.</summary>
public sealed partial class StackTraceViewModel : SmallToolViewModel
{
    public const string SettingsId = "stack-trace";
    private const string DefaultApp = "Default app";

    private readonly Func<IReadOnlyList<CodeOpener>> _findEditors;
    private IReadOnlyList<CodeOpener> _editors = [];
    // The different exceptions of the text, with how many times each is in it.
    private IReadOnlyList<(IReadOnlyList<TraceError> Errors, int Times)> _traces = [];
    private Task<List<string>>? _files;
    private string? _filesRoot;
    private int _version;
    private bool _loading;

    public StackTraceViewModel(IToolHost host, Func<IReadOnlyList<CodeOpener>>? findEditors = null)
        : base(host)
    {
        _findEditors = findEditors ?? CodeOpener.Find;
        host.Workspace.FolderChanged += (_, _) =>
        {
            _files = null;
            _ = LocateAsync();
        };
        _ = LoadEditorsAsync();
    }

    [ObservableProperty]
    private string _input = string.Empty;

    [ObservableProperty]
    private bool _onlyMine = true;

    [ObservableProperty]
    private string _summary = "Paste an exception: from a log, Visual Studio, the event viewer or a JSON log line.";

    public ObservableCollection<TraceRowViewModel> Rows { get; } = [];

    public ObservableCollection<string> Editors { get; } = [];

    [ObservableProperty]
    private string? _selectedEditor;

    public bool HasRows => Rows.Count > 0;

    partial void OnInputChanged(string value) => Read();

    partial void OnOnlyMineChanged(bool value) => Show();

    partial void OnSelectedEditorChanged(string? value)
    {
        if (!_loading && value is not null)
        {
            Host.Settings.Save(SettingsId, new StackTraceToolSettings { Editor = value }, StackTraceJsonContext.Default.StackTraceToolSettings);
        }
    }

    protected override string Example => """
        System.InvalidOperationException: The order can't be closed.
         ---> System.Collections.Generic.KeyNotFoundException: The given key 'EUR' was not present in the dictionary.
           at System.Collections.Generic.Dictionary`2.get_Item(TKey key)
           at Bookstore.Orders.PriceList.<>c__DisplayClass3_0.<Total>b__0(OrderLine line) in C:\src\bookstore\Orders\PriceList.cs:line 27
           at System.Linq.Enumerable.Sum[TSource](IEnumerable`1 source, Func`2 selector)
           at Bookstore.Orders.PriceList.Total(Order order) in C:\src\bookstore\Orders\PriceList.cs:line 26
           --- End of inner exception stack trace ---
           at Bookstore.Orders.OrderService.<CloseAsync>d__4.MoveNext() in C:\src\bookstore\Orders\OrderService.cs:line 58
        --- End of stack trace from previous location ---
           at System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw()
           at System.Runtime.CompilerServices.TaskAwaiter.HandleNonSuccessAndDebuggerNotification(Task task)
           at Bookstore.Orders.OrdersController.<Close>d__2.MoveNext() in C:\src\bookstore\Orders\OrdersController.cs:line 33
        --- End of stack trace from previous location ---
           at Microsoft.AspNetCore.Mvc.Infrastructure.ControllerActionInvoker.<InvokeActionMethodAsync>g__Logged|12_1(ControllerActionInvoker invoker)
        """;

    protected override void OnPaste(string text) => Input = text;

    private async Task LoadEditorsAsync()
    {
        var found = await Task.Run(_findEditors).ConfigureAwait(true);
        _loading = true;
        _editors = found;
        foreach (var editor in found)
        {
            Editors.Add(editor.Name);
        }

        Editors.Add(DefaultApp);
        var saved = Host.Settings.Load(SettingsId, StackTraceJsonContext.Default.StackTraceToolSettings)?.Editor;
        SelectedEditor = saved is not null && Editors.Contains(saved) ? saved : Editors[0];
        _loading = false;
    }

    private void Read()
    {
        _traces = string.IsNullOrWhiteSpace(Input) ? []
            : [.. StackTraceParser.ParseAll(Input).GroupBy(t => StackTraceParser.ToText(t, onlyMine: false), StringComparer.Ordinal).Select(g => (g.First(), g.Count()))];
        Show();
    }

    private void Show()
    {
        Rows.Clear();
        var hidden = 0;
        foreach (var (errors, times) in _traces)
        {
            for (var i = 0; i < errors.Count; i++)
            {
                if (errors[i].Type.Length > 0)
                {
                    Rows.Add(new TraceTitleViewModel(errors[i], i > 0, i == 0 ? times : 1));
                }

                foreach (var frame in errors[i].Frames)
                {
                    if (OnlyMine && frame.IsFramework)
                    {
                        hidden++;
                    }
                    else
                    {
                        Rows.Add(new TraceFrameViewModel(frame));
                    }
                }
            }
        }

        OnPropertyChanged(nameof(HasRows));
        var calls = _traces.Sum(t => t.Errors.Sum(e => e.Frames.Count));
        Summary = string.IsNullOrWhiteSpace(Input) ? "Paste an exception: from a log, Visual Studio, the event viewer or a JSON log line."
            : calls == 0 ? "No stack trace in that text: its lines start with \"at\"."
            : (_traces.Count > 1 ? $"{_traces.Count:N0} different exceptions, " : string.Empty) + SolutionRowViewModel.Plural(calls, "call") + (hidden > 0 ? $", {hidden} of .NET and libraries hidden" : string.Empty) + (_traces.Count > 1 ? ". The top call of each is where it broke." : ". The top one is where it broke.");
        _ = LocateAsync();
    }

    /// <summary>Looks for the files of the calls in the workspace; the list of its files is made once.</summary>
    internal async Task LocateAsync()
    {
        var version = ++_version;
        var frames = Rows.OfType<TraceFrameViewModel>().Where(f => f.IsMine).ToList();
        if (frames.Count == 0 || Host.Workspace.Folder is not { } root || !Directory.Exists(root))
        {
            return;
        }

        if (_files is null || _filesRoot != root)
        {
            _filesRoot = root;
            _files = Task.Run(() => FolderWalker.Files(root, n => n.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                || n.EndsWith(".vb", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".fs", StringComparison.OrdinalIgnoreCase)
                || n.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".razor", StringComparison.OrdinalIgnoreCase)).ToList());
        }

        var files = await _files.ConfigureAwait(true);
        if (version != _version)
        {
            return;
        }

        foreach (var frame in frames)
        {
            // Without the file (a Release build with no .pdb), the class usually has a file of its own.
            var wanted = frame.Frame.File ?? frame.Frame.ShortType + ".cs";
            frame.SetLocalPath(StackTraceParser.Match(wanted, files));
        }
    }

    [RelayCommand]
    private void Clear() => Input = string.Empty;

    [RelayCommand]
    private Task CopyCleanAsync() => CopyCommand.ExecuteAsync(string.Join(Environment.NewLine, _traces.Select(t => StackTraceParser.ToText(t.Errors, OnlyMine))));

    [RelayCommand]
    private async Task OpenFrameAsync(TraceFrameViewModel? frame)
    {
        if (frame?.LocalPath is not { } path)
        {
            return;
        }

        var editor = _editors.FirstOrDefault(e => e.Name == SelectedEditor);
        var opened = editor?.Open(path, frame.Frame.Line ?? 1) ?? await Host.Dialogs.OpenInSystemAsync(path).ConfigureAwait(true);
        if (!opened)
        {
            Host.Notifier.ShowError($"Couldn't open {path}.");
        }
        else if (editor is null && frame.Frame.Line is { } line)
        {
            Host.Notifier.ShowInfo($"Opened {Path.GetFileName(path)}: go to line {line}.");
        }
    }
}
