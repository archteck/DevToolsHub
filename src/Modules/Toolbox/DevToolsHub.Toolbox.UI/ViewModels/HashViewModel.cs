using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed partial class HashRow(HashValue value, bool matches) : ObservableObject
{
    public string Name => value.Name;

    public string Hex => value.Hex;

    public string Base64 => value.Base64;

    public bool Matches => matches;

    public bool IsWeak => value.Algorithm is HashAlgorithmKind.Md5 or HashAlgorithmKind.Sha1;
}

public sealed partial class HashViewModel(IToolHost host) : SmallToolViewModel(host), IDisposable, IAcceptsFiles
{
    private CancellationTokenSource? _fileRun;
    private IReadOnlyList<HashValue> _values = [];

    public ObservableCollection<HashRow> Rows { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTextMode))]
    private bool _isFileMode;

    [ObservableProperty]
    private string _text = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFile))]
    private string? _filePath;

    [ObservableProperty]
    private string _fileInfo = string.Empty;

    [ObservableProperty]
    private string _hmacKey = string.Empty;

    [ObservableProperty]
    private string _expected = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMatchResult))]
    private string? _matchResult;

    [ObservableProperty]
    private bool _matchFound;

    [ObservableProperty]
    private bool _isBusy;

    public bool IsTextMode => !IsFileMode;

    public bool HasFile => FilePath is not null;

    public bool HasMatchResult => MatchResult is not null;

    partial void OnTextChanged(string value) => RefreshText();

    partial void OnHmacKeyChanged(string value)
    {
        if (IsFileMode)
        {
            _ = HashFileAsync();
        }
        else
        {
            RefreshText();
        }
    }

    partial void OnIsFileModeChanged(bool value)
    {
        if (value)
        {
            _ = HashFileAsync();
        }
        else
        {
            RefreshText();
        }
    }

    partial void OnExpectedChanged(string value) => Show(_values);

    [RelayCommand]
    private async Task ChooseFileAsync()
    {
        var path = await Host.Dialogs.OpenFileAsync("Choose a file to hash").ConfigureAwait(true);
        if (path is not null)
        {
            await OpenFileAsync(path).ConfigureAwait(true);
        }
    }

    public Task OpenFilesAsync(IReadOnlyList<string> paths) => paths.Count > 0 ? OpenFileAsync(paths[0]) : Task.CompletedTask;

    /// <summary>Hashes a file chosen or dropped on the tool.</summary>
    public async Task OpenFileAsync(string path)
    {
        FilePath = path;
        IsFileMode = true;
        await HashFileAsync().ConfigureAwait(true);
    }

    protected override string? Example => ToolExamples.Hash;

    protected override void OnPaste(string text)
    {
        IsFileMode = false;
        Text = text;
    }

    private void RefreshText()
    {
        if (IsFileMode)
        {
            return;
        }

        Show(Text.Length == 0 && HmacKey.Length == 0 ? [] : Hashing.ComputeText(Text, HmacKey));
    }

    /// <summary>The tool was closed: a big file still being read isn't read to its end.</summary>
    public void Dispose() => _fileRun?.Cancel();

    private async Task HashFileAsync()
    {
        if (FilePath is not { } path)
        {
            Show([]);
            return;
        }

        if (_fileRun is not null)
        {
            await _fileRun.CancelAsync().ConfigureAwait(true);
        }

        using var run = new CancellationTokenSource();
        _fileRun = run;
        IsBusy = true;
        try
        {
            var size = new FileInfo(path).Length;
            FileInfo = $"{Path.GetFileName(path)} · {Sizes.Format(size)}";
            var values = await Task.Run(() => Hashing.ComputeFileAsync(path, HmacKey, run.Token), run.Token).ConfigureAwait(true);
            if (!run.IsCancellationRequested)
            {
                Show(values);
            }
        }
        catch (OperationCanceledException)
        {
            // A newer run replaced this one.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError($"Couldn't read the file: {ex.Message}");
            Show([]);
        }
        finally
        {
            if (_fileRun == run)
            {
                _fileRun = null;
                IsBusy = false;
            }
        }
    }

    private void Show(IReadOnlyList<HashValue> values)
    {
        _values = values;
        var match = Hashing.Match(values, Expected);
        Rows.Clear();
        foreach (var value in values)
        {
            Rows.Add(new HashRow(value, match == value));
        }

        MatchFound = match is not null;
        MatchResult = string.IsNullOrWhiteSpace(Expected) || values.Count == 0
            ? null
            : match is not null ? $"Matches the {match.Name} value." : "Doesn't match any of the values.";
    }
}
