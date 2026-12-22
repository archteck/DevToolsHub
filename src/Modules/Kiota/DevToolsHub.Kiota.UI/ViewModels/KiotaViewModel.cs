using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Kiota.Core.Interfaces;
using DevToolsHub.Kiota.Core.Models;
using DevToolsHub.Kiota.Core.Services;

namespace DevToolsHub.Kiota.UI.ViewModels;

public partial class KiotaViewModel : ViewModelBase, IDisposable
{
    private readonly IKiotaService _kiotaService;
    private readonly ISettingsService _settingsService;
    private readonly IUiService _uiService;
    private CancellationTokenSource? _operationCancellationSource;
    private bool _isApplyingProfile;
    private bool _initialized;

    public const string RecentProfilesKey = "Kiota.RecentProfiles";
    public const int MaxRecentProfiles = 10;

    private static readonly HashSet<string> _commandPreviewInputs =
    [
        nameof(Url), nameof(Namespace), nameof(ClientName), nameof(Language), nameof(AccessModifier),
        nameof(DestinationFolder), nameof(IncludePathsText), nameof(ExcludePathsText)
    ];

    public KiotaViewModel(
        IKiotaService kiotaService,
        ISettingsService settingsService,
        IUiService uiService)
    {
        _kiotaService = kiotaService;
        _settingsService = settingsService;
        _uiService = uiService;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGeneratorButtonEnabled))]
    [NotifyPropertyChangedFor(nameof(UrlValidationError))]
    [NotifyPropertyChangedFor(nameof(HasUrlValidationError))]
    [NotifyPropertyChangedFor(nameof(IsInputValid))]
    private string _url = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUrlMode))]
    [NotifyPropertyChangedFor(nameof(UrlValidationError))]
    [NotifyPropertyChangedFor(nameof(HasUrlValidationError))]
    [NotifyPropertyChangedFor(nameof(IsInputValid))]
    [NotifyPropertyChangedFor(nameof(IsGeneratorButtonEnabled))]
    private bool _isFileMode;

    public bool IsUrlMode => !IsFileMode;

    [ObservableProperty]
    private string _namespace = string.Empty;

    [ObservableProperty]
    private string _clientName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAccessModifierVisible))]
    private string _language = DefaultLanguage;

    /// <summary>What kiota itself uses when no language is given; shown instead of an empty box.</summary>
    public const string DefaultLanguage = "C#";

    [ObservableProperty]
    private string _accessModifier = "";

    // One pattern per line (or separated by commas), e.g. /users/** or /orders/{id}#GET
    [ObservableProperty]
    private string _includePathsText = string.Empty;

    [ObservableProperty]
    private string _excludePathsText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLockInfo))]
    private string _lockInfo = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOpenOutputFolder))]
    private string _lastOutputFolder = string.Empty;

    [ObservableProperty]
    private GenerationProfile? _selectedRecentProfile;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KiotaVersionText))]
    private string _kiotaVersion = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGeneratorButtonEnabled))]
    [NotifyPropertyChangedFor(nameof(IsUpdateButtonEnabled))]
    [NotifyPropertyChangedFor(nameof(IsRefreshButtonEnabled))]
    [NotifyPropertyChangedFor(nameof(DestinationValidationError))]
    [NotifyPropertyChangedFor(nameof(HasDestinationValidationError))]
    [NotifyPropertyChangedFor(nameof(IsDestinationValid))]
    [NotifyPropertyChangedFor(nameof(IsInputValid))]
    private string _destinationFolder = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(LogLines))]
    [NotifyPropertyChangedFor(nameof(HasStatusMessage))]
    [NotifyPropertyChangedFor(nameof(HasLog))]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(LogLines))]
    [NotifyPropertyChangedFor(nameof(HasError))]
    [NotifyPropertyChangedFor(nameof(HasLog))]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGeneratorButtonEnabled))]
    [NotifyPropertyChangedFor(nameof(IsUpdateButtonEnabled))]
    [NotifyPropertyChangedFor(nameof(IsRefreshButtonEnabled))]
    [NotifyPropertyChangedFor(nameof(IsLoading))]
    [NotifyPropertyChangedFor(nameof(CanCancelOperation))]
    [NotifyPropertyChangedFor(nameof(CanOpenOutputFolder))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCancelOperation))]
    [NotifyPropertyChangedFor(nameof(CancelButtonText))]
    [NotifyPropertyChangedFor(nameof(IsCanceling))]
    private bool _isCancellationRequested;

    public bool CanCancelOperation => IsBusy && !IsCancellationRequested;
    public bool IsCanceling => IsBusy && IsCancellationRequested;
    public string CancelButtonText => IsCancellationRequested ? "Canceling..." : "Cancel Current Operation";
    public bool IsLoading => IsBusy;
    public bool HasLockInfo => !string.IsNullOrWhiteSpace(LockInfo);
    public bool CanOpenOutputFolder => !IsBusy && Directory.Exists(LastOutputFolder);
    /// <summary>The pickers and dialogs; the view gives the hub's implementation its window.</summary>
    internal IUiService Ui => _uiService;

    public bool HasRecentProfiles => RecentProfiles.Count > 0;
    public ObservableCollection<GenerationProfile> RecentProfiles { get; } = [];
    public string KiotaVersionText => string.IsNullOrWhiteSpace(KiotaVersion) ? "Kiota: not detected" : $"Kiota {KiotaVersion}";

    public string CommandPreview => _kiotaService.BuildGenerateCommandPreview(
        Url, Namespace, ClientName, Language, AccessModifier, DestinationFolder,
        SplitPatterns(IncludePathsText), SplitPatterns(ExcludePathsText));
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasLog => HasStatusMessage || HasError;
    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);
    public string StatusText => BuildStatusText();

    /// <summary>The log split into lines; lines from an error message are always shown as errors.</summary>
    public IReadOnlyList<LogLine> LogLines
    {
        get
        {
            var lines = new List<LogLine>();
            foreach (var line in SplitLines(StatusMessage))
            {
                lines.Add(new LogLine(line, LogLine.Classify(line)));
            }

            foreach (var line in SplitLines(ErrorMessage))
            {
                lines.Add(new LogLine(line, LogLineKind.Error));
            }

            return lines;
        }
    }

    private static string[] SplitLines(string text)
        => string.IsNullOrEmpty(text)
            ? []
            : text.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n');
    public string UrlValidationError => ValidateUrl();
    /// <summary>"Required" isn't an error to show on an empty form: Generate stays off until it's filled in.</summary>
    public bool HasUrlValidationError => !string.IsNullOrWhiteSpace(Url) && !string.IsNullOrWhiteSpace(UrlValidationError);
    public string DestinationValidationError => ValidateDestinationFolder();
    public bool HasDestinationValidationError => !string.IsNullOrWhiteSpace(DestinationFolder) && !string.IsNullOrWhiteSpace(DestinationValidationError);
    public bool IsDestinationValid => string.IsNullOrWhiteSpace(DestinationValidationError);
    public bool IsInputValid => string.IsNullOrWhiteSpace(UrlValidationError) && IsDestinationValid;

    public ObservableCollection<string> Languages { get; } = new(["C#", "Dart", "Go", "HTTP", "Java", "PHP", "Python", "Ruby", "TypeScript"]);
    public ObservableCollection<string> AccessModifiers { get; } = new(["","Public", "Internal", "Protected"]);
    public bool IsAccessModifierVisible => Language == "C#";
    public bool IsGeneratorButtonEnabled =>
        !IsBusy && IsInputValid;

    public bool IsUpdateButtonEnabled =>
        !IsBusy && IsDestinationValid;

    public bool IsRefreshButtonEnabled =>
        !IsBusy && IsDestinationValid;

    /// <summary>Loads the recent profiles and checks the installed Kiota version.</summary>
    public async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        try
        {
            await LoadRecentProfilesAsync();
        }
        catch (Exception)
        {
            // Persisted state is a convenience; never block the tool on it.
        }

        await RefreshKiotaVersionAsync();
    }

    partial void OnSelectedRecentProfileChanged(GenerationProfile? value)
    {
        if (value is not null)
        {
            ApplyProfile(value);
        }
    }

    partial void OnDestinationFolderChanged(string value)
    {
        _ = LoadLockInfoAsync(value);
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is not null && _commandPreviewInputs.Contains(e.PropertyName))
        {
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(CommandPreview)));
        }
    }

    public void ApplyProfile(GenerationProfile profile)
    {
        _isApplyingProfile = true;
        try
        {
            IsFileMode = profile.IsFileMode;
            Url = profile.Url;
            Namespace = profile.Namespace;
            ClientName = profile.ClientName;
            Language = Languages.Contains(profile.Language) ? profile.Language : DefaultLanguage;
            AccessModifier = AccessModifiers.Contains(profile.AccessModifier) ? profile.AccessModifier : string.Empty;
            IncludePathsText = string.Join(Environment.NewLine, profile.IncludePaths);
            ExcludePathsText = string.Join(Environment.NewLine, profile.ExcludePaths);
            DestinationFolder = profile.DestinationFolder;
        }
        finally
        {
            _isApplyingProfile = false;
        }
    }

    public GenerationProfile CaptureProfile() => new()
    {
        Url = Url,
        IsFileMode = IsFileMode,
        Namespace = Namespace,
        ClientName = ClientName,
        Language = Language,
        AccessModifier = AccessModifier,
        DestinationFolder = DestinationFolder,
        IncludePaths = SplitPatterns(IncludePathsText),
        ExcludePaths = SplitPatterns(ExcludePathsText),
        LastUsed = DateTimeOffset.Now
    };

    private async Task LoadRecentProfilesAsync()
    {
        var json = await _settingsService.GetStringAsync(RecentProfilesKey);
        if (string.IsNullOrWhiteSpace(json))
        {
            return;
        }

        var profiles = JsonSerializer.Deserialize<List<GenerationProfile>>(json) ?? [];
        RecentProfiles.Clear();
        foreach (var profile in profiles.OrderByDescending(p => p.LastUsed).Take(MaxRecentProfiles))
        {
            RecentProfiles.Add(profile);
        }

        OnPropertyChanged(nameof(HasRecentProfiles));
    }

    private async Task RememberProfileAsync(GenerationProfile profile)
    {
        var existing = RecentProfiles.FirstOrDefault(p => p.IsSameTarget(profile));
        if (existing is not null)
        {
            RecentProfiles.Remove(existing);
        }

        RecentProfiles.Insert(0, profile);
        while (RecentProfiles.Count > MaxRecentProfiles)
        {
            RecentProfiles.RemoveAt(RecentProfiles.Count - 1);
        }

        OnPropertyChanged(nameof(HasRecentProfiles));

        try
        {
            await _settingsService.SetStringAsync(RecentProfilesKey, JsonSerializer.Serialize(RecentProfiles.ToList()));
        }
        catch (Exception)
        {
            // Not critical: the profile stays in memory for this session.
        }
    }

    [RelayCommand]
    private async Task ForgetRecentProfiles()
    {
        RecentProfiles.Clear();
        SelectedRecentProfile = null;
        OnPropertyChanged(nameof(HasRecentProfiles));
        await _settingsService.SetStringAsync(RecentProfilesKey, "[]");
    }

    public async Task LoadLockInfoAsync(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            LockInfo = string.Empty;
            return;
        }

        var lockFile = await _kiotaService.ReadLockAsync(folder);
        if (!string.Equals(folder, DestinationFolder, StringComparison.Ordinal))
        {
            // The destination changed while the file was being read.
            return;
        }

        if (lockFile is null)
        {
            LockInfo = string.Empty;
            return;
        }

        var languageLabel = _kiotaService.GetLanguageLabel(lockFile.Language) ?? lockFile.Language;
        LockInfo = $"Existing client found (kiota-lock.json): {lockFile.ClientClassName} · {languageLabel} · " +
                   $"{lockFile.DescriptionLocation}. Update and Refresh will use it.";

        if (_isApplyingProfile)
        {
            return;
        }

        // Fill only what the user has not typed, so nothing they entered is overwritten.
        if (string.IsNullOrWhiteSpace(Url))
        {
            IsFileMode = !Uri.TryCreate(lockFile.DescriptionLocation, UriKind.Absolute, out var uri)
                         || uri.Scheme is not ("http" or "https");
            Url = lockFile.DescriptionLocation;
        }

        if (string.IsNullOrWhiteSpace(Namespace))
        {
            Namespace = lockFile.ClientNamespaceName;
        }

        if (string.IsNullOrWhiteSpace(ClientName))
        {
            ClientName = lockFile.ClientClassName;
        }

        // The default language gives way to the one of the existing client.
        if ((string.IsNullOrWhiteSpace(Language) || Language == DefaultLanguage) && Languages.Contains(languageLabel))
        {
            Language = languageLabel;
        }

        if (Language == "C#" && string.IsNullOrWhiteSpace(AccessModifier) &&
            AccessModifiers.Contains(lockFile.TypeAccessModifier))
        {
            AccessModifier = lockFile.TypeAccessModifier;
        }

        if (string.IsNullOrWhiteSpace(IncludePathsText) && lockFile.IncludePatterns.Count > 0)
        {
            IncludePathsText = string.Join(Environment.NewLine, lockFile.IncludePatterns);
        }

        if (string.IsNullOrWhiteSpace(ExcludePathsText) && lockFile.ExcludePatterns.Count > 0)
        {
            ExcludePathsText = string.Join(Environment.NewLine, lockFile.ExcludePatterns);
        }
    }

    private async Task RefreshKiotaVersionAsync()
    {
        try
        {
            KiotaVersion = await _kiotaService.GetKiotaVersionAsync() ?? string.Empty;
        }
        catch (Exception)
        {
            KiotaVersion = string.Empty;
        }
    }

    public static IReadOnlyList<string> SplitPatterns(string text)
        => string.IsNullOrWhiteSpace(text)
            ? []
            : text.Split(['\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Handles a file or folder dropped on the window.</summary>
    public void HandleDroppedPath(string path)
    {
        if (Directory.Exists(path))
        {
            DestinationFolder = path;
            return;
        }

        if (File.Exists(path))
        {
            IsFileMode = true;
            Url = path;
        }
    }

    [RelayCommand]
    private async Task OpenOutputFolder()
    {
        if (!await _uiService.OpenFolderInFileManagerAsync(LastOutputFolder))
        {
            ErrorMessage = $"Could not open folder: {LastOutputFolder}";
        }
    }

    [RelayCommand]
    private async Task CopyCommand() => await _uiService.CopyToClipboardAsync(CommandPreview);

    [RelayCommand]
    private async Task CopyLog() => await _uiService.CopyToClipboardAsync(StatusText);

    [RelayCommand]
    private void ClearLog()
    {
        StatusMessage = string.Empty;
        ErrorMessage = string.Empty;
    }

    [RelayCommand]
    private async Task ChooseEndpoints()
    {
        if (!string.IsNullOrWhiteSpace(UrlValidationError))
        {
            ErrorMessage = UrlValidationError;
            return;
        }

        if (IsBusy)
        {
            return;
        }

        OperationResult<IReadOnlyList<EndpointNode>> result;
        try
        {
            IsBusy = true;
            ErrorMessage = string.Empty;
            StatusMessage = "Reading paths from the OpenAPI description...";
            result = await _kiotaService.ShowEndpointsAsync(Url);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Could not read the OpenAPI description: {ex.Message}";
            return;
        }
        finally
        {
            IsBusy = false;
        }

        if (!result.IsSuccess || result.Value is null)
        {
            ErrorMessage = string.IsNullOrWhiteSpace(result.Details) ? result.Message : $"{result.Message}\n{result.Details}";
            return;
        }

        StatusMessage = result.Message;
        var selection = await _uiService.PickEndpointsAsync(result.Value,
            new EndpointSelection(SplitPatterns(IncludePathsText), SplitPatterns(ExcludePathsText)));
        if (selection is null)
        {
            return;
        }

        IncludePathsText = string.Join(Environment.NewLine, selection.IncludePaths);
        ExcludePathsText = string.Join(Environment.NewLine, selection.ExcludePaths);
        StatusMessage = (selection.IncludePaths.Count, selection.ExcludePaths.Count) switch
        {
            (0, 0) => "All paths selected: no filter.",
            (var i, 0) => $"{i} include pattern(s) set from the endpoint picker.",
            (0, var e) => $"{e} exclude pattern(s) set from the endpoint picker.",
            var (i, e) => $"{i} include and {e} exclude pattern(s) set from the endpoint picker.",
        };
    }

    [RelayCommand]
    private async Task BrowseOpenApiFile()
    {
        var file = await _uiService.OpenFilePickerAsync("Select OpenAPI specification", ["*.json", "*.yaml", "*.yml"]);
        if (file is not null)
        {
            Url = file;
        }
    }

    [RelayCommand]
    private async Task BrowseFolder()
    {
        var folder = await _uiService.OpenFolderPickerAsync("Select destination folder");
        if (folder is not null)
        {
            DestinationFolder = folder;
        }
    }

    [RelayCommand]
    private async Task GenerateClient()
    {
        if (!IsInputValid)
        {
            ErrorMessage = "Please fix validation errors before generating the client.";
            return;
        }

        var profile = CaptureProfile();
        var succeeded = await RunBusyOperationAsync("Generating client...", ct =>
            _kiotaService.GenerateClient(Url, Namespace, ClientName, Language, AccessModifier, DestinationFolder,
                clean: false, profile.IncludePaths, profile.ExcludePaths, ct));
        if (succeeded)
        {
            await RememberProfileAsync(profile);
        }
    }

    [RelayCommand]
    private async Task UpdateClient()
    {
        if (!IsDestinationValid)
        {
            ErrorMessage = DestinationValidationError;
            return;
        }

        await RunBusyOperationAsync("Updating client...", ct => _kiotaService.UpdateClient(DestinationFolder, ct));
    }

    [RelayCommand]
    private async Task RefreshClient()
    {
        if (!IsDestinationValid)
        {
            ErrorMessage = DestinationValidationError;
            return;
        }

        // Kiota empties the folder first (--clean-output), whatever is in it.
        var contents = await Task.Run(() => OutputFolder.Read(DestinationFolder));
        if (contents.Files > 0 && !await _uiService.ConfirmAsync("Refresh this client?", contents.Warning(DestinationFolder), "Delete and regenerate"))
        {
            StatusMessage = "Refresh cancelled: nothing was changed.";
            return;
        }

        await RunBusyOperationAsync("Refreshing from kiota-lock.json...", ct =>
            _kiotaService.RefreshFromLock(DestinationFolder, Language, AccessModifier, ct));
    }

    [RelayCommand]
    private void CancelCurrentOperation()
    {
        if (!IsBusy || _operationCancellationSource is null || _operationCancellationSource.IsCancellationRequested)
        {
            return;
        }

        // Update state before cancelling: Cancel() may run the operation's
        // continuation synchronously, which sets the final "Operation canceled." status.
        IsCancellationRequested = true;
        ErrorMessage = string.Empty;
        StatusMessage = "Cancellation requested...";
        _operationCancellationSource.Cancel();
    }

    /// <summary>The tool was closed: a kiota that still runs is stopped.</summary>
    public void Dispose()
    {
        _operationCancellationSource?.Cancel();
        GC.SuppressFinalize(this);
    }

    private async Task<bool> RunBusyOperationAsync(string pendingStatus, Func<CancellationToken, Task<OperationResult>> operation)
    {
        if (IsBusy)
        {
            return false;
        }

        using var cts = new CancellationTokenSource();
        _operationCancellationSource = cts;

        try
        {
            IsBusy = true;
            IsCancellationRequested = false;
            ErrorMessage = string.Empty;
            StatusMessage = pendingStatus;
            var result = await operation(cts.Token);
            SetResultState(result);
            if (result.IsSuccess)
            {
                LastOutputFolder = DestinationFolder;
                _ = LoadLockInfoAsync(DestinationFolder);
            }

            return result.IsSuccess;
        }
        catch (OperationCanceledException)
        {
            ErrorMessage = string.Empty;
            StatusMessage = "Operation canceled.";
            return false;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            return false;
        }
        finally
        {
            _operationCancellationSource = null;
            IsCancellationRequested = false;
            IsBusy = false;
        }
    }

    private void SetResultState(OperationResult result)
    {
        if (!result.IsSuccess)
        {
            ErrorMessage = string.IsNullOrWhiteSpace(result.Details)
                ? result.Message
                : $"{result.Message}\n{result.Details}";
            return;
        }

        StatusMessage = string.IsNullOrWhiteSpace(result.Details)
            ? result.Message
            : $"{result.Message}\n{result.Details}";
    }

    private string BuildStatusText()
    {
        if (string.IsNullOrWhiteSpace(StatusMessage))
        {
            return ErrorMessage;
        }

        if (string.IsNullOrWhiteSpace(ErrorMessage))
        {
            return StatusMessage;
        }

        return $"{StatusMessage}\n{ErrorMessage}";
    }

    private string ValidateUrl()
    {
        if (string.IsNullOrWhiteSpace(Url))
        {
            return "OpenAPI URL or file path is required.";
        }

        if (IsFileMode)
        {
            return File.Exists(Url) ? string.Empty : "Selected OpenAPI file does not exist.";
        }

        if (!Uri.TryCreate(Url, UriKind.Absolute, out var uri))
        {
            return "OpenAPI URL must be an absolute URL.";
        }

        return uri.Scheme is "http" or "https"
            ? string.Empty
            : "OpenAPI URL must start with http:// or https://.";
    }

    private string ValidateDestinationFolder()
    {
        if (string.IsNullOrWhiteSpace(DestinationFolder))
        {
            return "Destination folder is required.";
        }

        return Directory.Exists(DestinationFolder)
            ? string.Empty
            : "Destination folder does not exist.";
    }
}
