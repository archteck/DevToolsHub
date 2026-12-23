using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

/// <summary>A published folder: all its assemblies in a table, the ones to look at first.</summary>
public sealed partial class AssemblyInfoViewModel
{
    private CancellationTokenSource? _reading;
    private AssemblyFolder? _folder;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowsFile))]
    private bool _isFolder;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowsFile))]
    private bool _isReading;

    /// <summary>The layout for one file, which is also the one with nothing open.</summary>
    public bool ShowsFile => !IsFolder;

    [ObservableProperty]
    private string _folderPath = string.Empty;

    [ObservableProperty]
    private string _folderText = string.Empty;

    [ObservableProperty]
    private string _fileFilter = string.Empty;

    /// <summary>A published app brings many: they only show when there is something to look at in them.</summary>
    [ObservableProperty]
    private bool _hideMicrosoft = true;

    [ObservableProperty]
    private IReadOnlyList<AssemblyFile> _files = [];

    [ObservableProperty]
    private AssemblyFile? _selectedFile;

    partial void OnFileFilterChanged(string value) => FilterFiles();

    partial void OnHideMicrosoftChanged(bool value) => FilterFiles();

    partial void OnSelectedFileChanged(AssemblyFile? value)
    {
        if (IsFolder)
        {
            (Path, Error, Report) = (value?.Path ?? FolderPath, null, value?.Report);
            Filter();
        }
    }

    [RelayCommand]
    private async Task OpenFolderAsync()
    {
        if (await Host.Dialogs.PickFolderAsync("Open a published folder").ConfigureAwait(true) is { } folder)
        {
            await LoadFolderAsync(folder).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private Task CopyCsvAsync() => Files.Count == 0 ? Task.CompletedTask : CopyCommand.ExecuteAsync(AssemblyFolder.ToCsv(Files));

    /// <summary>A file, or a folder with them.</summary>
    public Task LoadAnyAsync(string path)
    {
        if (Directory.Exists(path))
        {
            return LoadFolderAsync(path);
        }

        Load(path);
        return Task.CompletedTask;
    }

    public async Task LoadFolderAsync(string folder)
    {
        CloseFolder();
        using var reading = new CancellationTokenSource();
        _reading = reading;
        IsFolder = IsReading = true;
        (FolderPath, FolderText, Path, Error, Report) = (folder, "Reading...", folder, null, null);
        Filter();
        try
        {
            var read = await Task.Run(() => AssemblyFolder.Read(folder, reading.Token), reading.Token).ConfigureAwait(true);
            if (!ReferenceEquals(_reading, reading))
            {
                return;
            }

            if (read.Files.Count == 0)
            {
                CloseFolder();
                Error = $"There is no .NET assembly in {folder}.";
                return;
            }

            _folder = read;
            FilterFiles();
            FolderText = Describe(read);
            SelectedFile = Files.Count > 0 ? Files[0] : null;
        }
        catch (OperationCanceledException)
        {
            // Another one was opened, or the tool was closed.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (ReferenceEquals(_reading, reading))
            {
                CloseFolder();
                Error = "Couldn't read the folder: " + ex.Message;
            }
        }
        finally
        {
            if (ReferenceEquals(_reading, reading))
            {
                _reading = null;
                IsReading = false;
            }
        }
    }

    private static string Describe(AssemblyFolder folder)
    {
        var parts = new List<string> { $"{folder.Files.Count:N0} assemblies" };
        var look = folder.Files.Count(f => f.HasProblems);
        parts.Add(look == 0 ? "nothing to look at" : $"{look:N0} to look at");
        if (folder.Native > 0)
        {
            parts.Add($"{folder.Native:N0} native {(folder.Native == 1 ? "file" : "files")} left out");
        }

        if (folder.Unreadable.Count > 0)
        {
            parts.Add($"{folder.Unreadable.Count:N0} couldn't be read, such as {folder.Unreadable[0]}");
        }

        return string.Join(" · ", parts) + (folder.IsPartial ? $". Only the first {AssemblyFolder.MaxFiles:N0} files were read." : string.Empty);
    }

    private void FilterFiles()
    {
        var text = FileFilter.Trim();
        var selected = SelectedFile;
        Files = _folder is null ? []
            : [.. _folder.Files.Where(f => (!HideMicrosoft || !f.IsMicrosoft || f.HasProblems)
                && (text.Length == 0 || ((string[])[f.RelativePath, f.Report.Name, f.Version, f.FileVersion, f.ProductVersion, f.Framework, f.Platform, f.IsDebug ? "Debug" : "Release"]).Any(v => v.Contains(text, StringComparison.OrdinalIgnoreCase))))];
        SelectedFile = selected is not null && Files.Contains(selected) ? selected : null;
    }

    private void CloseFolder()
    {
        var reading = _reading;
        _reading = null;
        reading?.Cancel();
        _folder = null;
        IsFolder = IsReading = false;
        FileFilter = string.Empty;
        FilterFiles();
    }

    public void Dispose()
    {
        var reading = _reading;
        _reading = null;
        reading?.Cancel();
    }
}
