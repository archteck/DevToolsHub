using CommunityToolkit.Mvvm.ComponentModel;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed partial class JwtViewModel(IToolHost host, TimeProvider? clock = null) : SmallToolViewModel(host)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    [ObservableProperty]
    private string _token = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasToken), nameof(IsEmpty))]
    private JwtDecoded? _decoded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    [ObservableProperty]
    private string _status = string.Empty;

    /// <summary>good, warn or bad: the colour of the status pill.</summary>
    [ObservableProperty]
    private string _statusKind = "good";

    public bool HasToken => Decoded is not null;

    public bool HasError => Error is not null;

    public bool IsEmpty => Decoded is null && Error is null;

    partial void OnTokenChanged(string value)
    {
        var result = JwtDecoder.Decode(value);
        Decoded = result.Token;
        Error = result.Error;
        OnPropertyChanged(nameof(IsEmpty));
        if (result.Token is not { } token)
        {
            Status = string.Empty;
            return;
        }

        var now = _clock.GetUtcNow();
        if (token.IsExpiredAt(now))
        {
            (Status, StatusKind) = ($"Expired {Timestamps.Relative(token.Expires!.Value - now)}", "bad");
        }
        else if (token.IsNotYetValidAt(now))
        {
            (Status, StatusKind) = ($"Not valid yet: starts {Timestamps.Relative(token.NotBefore!.Value - now)}", "warn");
        }
        else if (token.Expires is { } expires)
        {
            (Status, StatusKind) = ($"Valid, expires {Timestamps.Relative(expires - now)}", "good");
        }
        else
        {
            (Status, StatusKind) = ("No expiry (exp)", "warn");
        }
    }

    protected override string? Example => ToolExamples.Jwt(_clock.GetUtcNow());

    protected override void OnPaste(string text) => Token = text.Trim();
}
