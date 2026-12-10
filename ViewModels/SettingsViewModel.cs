using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Input;
using Recyclr.Infrastructure;
using Recyclr.Services;

namespace Recyclr.ViewModels;

/// <summary>
/// The Settings page, and the first-run setup screen, which shares its connection fields.
/// Fields are text as typed; blank means "use the default". Saving a connection change
/// reconnects in place; detector changes apply as soon as they are saved.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    public const string WriteScope = "AllSites.Write";
    public const string ManageScope = "AllSites.Manage";
    public const string FullControlScope = "AllSites.FullControl";

    private readonly UserSettings _settings;
    private readonly AppConfig _defaults;
    private readonly AppConfig _running;

    /// <param name="settings">Where changes are saved.</param>
    /// <param name="defaults">The appsettings files alone: what blank fields fall back to.</param>
    /// <param name="running">What the app is connected with now, to tell when a reconnect is needed.</param>
    public SettingsViewModel(UserSettings settings, AppConfig defaults, AppConfig running)
    {
        _settings = settings;
        _defaults = defaults;
        _running = running;
        SaveCommand = new RelayCommand(Save, () => CanSave);
        ResetDetectorCommand = new RelayCommand(ResetDetector);
        ReconnectCommand = new RelayCommand(() => RequestReconnect?.Invoke(), () => NeedsReconnect && CanReconnect());
        ConnectCommand = new RelayCommand(Connect, () => CanConnect);
        UseSampleDataCommand = new RelayCommand(() => RequestSampleData?.Invoke());
        OpenSetupCommand = new RelayCommand(() => RequestSetup?.Invoke(), () => CanReconnect());
        OpenDataFolderCommand = new RelayCommand(() => OpenFolder?.Invoke(AppPaths.Data));
        CopyCommand = new RelayCommand<string>(text => CopyText?.Invoke(text));
        OpenUrlCommand = new RelayCommand<string>(url => OpenUrl?.Invoke(url));
        LoadFields();
    }

    /// <summary>Raised after a save, with the detector thresholds now in force.</summary>
    public event Action<DetectorOptions>? DetectorChanged;

    // Set by the window.
    /// <summary>Rebuilds the connection from the saved settings.</summary>
    public Action? RequestReconnect { get; set; }
    /// <summary>Switches to sample data for this session.</summary>
    public Action? RequestSampleData { get; set; }
    /// <summary>Goes back to the setup screen.</summary>
    public Action? RequestSetup { get; set; }
    public Action<string>? OpenFolder { get; set; }
    public Action<string>? OpenUrl { get; set; }
    public Action<string>? CopyText { get; set; }
    public Action? OpenLogs { get; set; }

    // ---------------------------------------------------------------- about & diagnostics

    /// <summary>What the app is running on, for the diagnostics: Microsoft 365, sample data or setup.</summary>
    public string RunningMode { get; init; } = "Microsoft 365";

    public string VersionText => AppInfo.VersionText;
    public string LogFolder => Log.Folder;

    public RelayCommand CopyDiagnosticsCommand => _copyDiagnostics ??= new RelayCommand(() =>
    {
        CopyText?.Invoke(AppInfo.Diagnostics(_running, RunningMode));
        MessageIsError = false;
        Message = "Diagnostics copied.";
    });
    private RelayCommand? _copyDiagnostics;

    public RelayCommand OpenLogsCommand => _openLogs ??= new RelayCommand(() => OpenLogs?.Invoke());
    private RelayCommand? _openLogs;

    /// <summary>Set by the main view model: no reconnecting in the middle of a restore.</summary>
    public Func<bool> CanReconnect { get; set; } = () => true;

    public RelayCommand SaveCommand { get; }
    public RelayCommand ResetDetectorCommand { get; }
    public RelayCommand ReconnectCommand { get; }
    public RelayCommand ConnectCommand { get; }
    public RelayCommand UseSampleDataCommand { get; }
    public RelayCommand OpenSetupCommand { get; }
    public RelayCommand OpenDataFolderCommand { get; }
    public RelayCommand<string> CopyCommand { get; }
    public RelayCommand<string> OpenUrlCommand { get; }

    // ---------------------------------------------------------------- setup screen

    public const string RegistrationsUrl = "https://entra.microsoft.com/#view/Microsoft_AAD_RegisteredApps/ApplicationsListBlade";
    public const string LocalhostRedirectUri = "http://localhost";

    /// <summary>The broker redirect URI for the client ID as typed (a placeholder until it is valid).</summary>
    public string BrokerRedirectUri =>
        $"ms-appx-web://microsoft.aad.brokerplugin/{(Guid.TryParse(Blank(_clientId) ?? _defaults.ClientId, out var id) ? id.ToString() : "<client-id>")}";

    /// <summary>The setup screen needs a client ID; Settings can leave it to the defaults.</summary>
    public bool CanConnect => (Blank(_clientId) ?? Blank(_defaults.ClientId)) is not null && !HasErrors;

    private void Connect()
    {
        if (!CanConnect || !TrySave()) return;
        RequestReconnect?.Invoke();
    }

    public DetectorOptions Detector => _settings.Detector;
    public string DataFolder => AppPaths.Data;

    // ---------------------------------------------------------------- what's running

    public string ModeText => _running.IsDemo
        ? string.IsNullOrWhiteSpace(_running.ClientId)
            ? "Running on sample data. Enter a client ID and save to connect to Microsoft 365."
            : "Running on sample data because RECYCLR_DEMO=1 is set."
        : $"Connected with client ID {_running.ClientId}, tenant {_running.Tenant}, {_running.SharePointScopes.FirstOrDefault()}.";

    public bool IsSampleData => _running.IsDemo;

    // ---------------------------------------------------------------- fields

    private string _clientId = "";
    public string ClientId { get => _clientId; set { if (Set(ref _clientId, value)) Edited(); } }

    private string _tenant = "";
    public string Tenant { get => _tenant; set { if (Set(ref _tenant, value)) Edited(); } }

    // SharePoint caps what the app can do at this permission, whatever the user's own rights.
    private string _scope = FullControlScope;
    public bool UseFullControlScope { get => Is(FullControlScope); set { if (value) SetScope(FullControlScope); } }
    public bool UseManageScope { get => Is(ManageScope); set { if (value) SetScope(ManageScope); } }
    public bool UseWriteScope { get => Is(WriteScope); set { if (value) SetScope(WriteScope); } }

    private bool Is(string scope) => string.Equals(_scope, scope, StringComparison.OrdinalIgnoreCase);

    private void SetScope(string scope)
    {
        if (Is(scope)) return;
        _scope = scope;
        OnPropertyChanged(nameof(UseFullControlScope));
        OnPropertyChanged(nameof(UseManageScope));
        OnPropertyChanged(nameof(UseWriteScope));
        Edited();
    }

    private string _minItems = "";
    public string MinItems { get => _minItems; set { if (Set(ref _minItems, value)) Edited(); } }

    private string _maxGap = "";
    public string MaxGapMinutes { get => _maxGap; set { if (Set(ref _maxGap, value)) Edited(); } }

    private string _lookback = "";
    public string LookbackDays { get => _lookback; set { if (Set(ref _lookback, value)) Edited(); } }

    // Placeholders show what a blank field means.
    public string ClientIdPlaceholder => string.IsNullOrEmpty(_defaults.ClientId) ? "Not set: sample data" : _defaults.ClientId;
    public string TenantPlaceholder => _defaults.Tenant;
    public string MinItemsPlaceholder => DetectorOptions.Default.MinItems.ToString(CultureInfo.CurrentCulture);
    public string MaxGapPlaceholder => DetectorOptions.Default.MaxGapMinutes.ToString(CultureInfo.CurrentCulture);
    public string LookbackPlaceholder => DetectorOptions.Default.LookbackDays.ToString(CultureInfo.CurrentCulture);

    private void LoadFields()
    {
        _clientId = _settings.ClientId ?? "";
        _tenant = _settings.Tenant ?? "";
        var scope = string.IsNullOrWhiteSpace(_settings.SharePointScope) ? _defaults.SharePointScopes.FirstOrDefault() : _settings.SharePointScope;
        _scope = scope ?? FullControlScope;
        _minItems = _settings.MinItems?.ToString(CultureInfo.CurrentCulture) ?? "";
        _maxGap = _settings.MaxGapMinutes?.ToString(CultureInfo.CurrentCulture) ?? "";
        _lookback = _settings.LookbackDays?.ToString(CultureInfo.CurrentCulture) ?? "";
        foreach (var name in new[] { nameof(ClientId), nameof(Tenant), nameof(UseWriteScope), nameof(UseManageScope), nameof(UseFullControlScope),
                                     nameof(MinItems), nameof(MaxGapMinutes), nameof(LookbackDays) })
            OnPropertyChanged(name);
        Changed();
    }

    // ---------------------------------------------------------------- validation

    public string? ClientIdError =>
        _clientId.Trim() is { Length: > 0 } id && !Guid.TryParse(id, out _)
            ? "A client ID looks like 00000000-0000-0000-0000-000000000000." : null;

    public string? TenantError =>
        _tenant.Trim() is { Length: > 0 } t && !IsTenant(t)
            ? "Use a tenant ID, a domain such as contoso.onmicrosoft.com, or \"organizations\"." : null;

    public string? MinItemsError => RangeError(_minItems, 10, 100_000, "items");
    public string? MaxGapError => RangeError(_maxGap, 1, 60, "minutes");
    public string? LookbackError => RangeError(_lookback, 1, 93, "days");

    public bool HasErrors =>
        ClientIdError is not null || TenantError is not null ||
        MinItemsError is not null || MaxGapError is not null || LookbackError is not null;

    private static bool IsTenant(string t) =>
        Guid.TryParse(t, out _) || t is "organizations" or "common" || TenantDomain().IsMatch(t);

    [GeneratedRegex(@"^[a-z0-9-]+(\.[a-z0-9-]+)+$", RegexOptions.IgnoreCase)]
    private static partial Regex TenantDomain();

    private static string? RangeError(string text, int min, int max, string unit) =>
        text.Trim().Length == 0 || (int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var n) && n >= min && n <= max)
            ? null
            : $"Enter {min:N0} to {max:N0} {unit}, or leave blank for the default.";

    private static int? ParseOrNull(string text) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var n) ? n : null;

    // ---------------------------------------------------------------- save

    private string? ScopeToSave =>
        // Only store the scope when it differs from the default, so changing the default later still applies.
        string.Equals(_scope, _defaults.SharePointScopes.FirstOrDefault(), StringComparison.OrdinalIgnoreCase) ? null : _scope;

    public bool HasChanges =>
        Blank(_clientId) != Blank(_settings.ClientId) ||
        Blank(_tenant) != Blank(_settings.Tenant) ||
        ScopeToSave != Blank(_settings.SharePointScope) ||
        ParseOrNull(_minItems) != _settings.MinItems ||
        ParseOrNull(_maxGap) != _settings.MaxGapMinutes ||
        ParseOrNull(_lookback) != _settings.LookbackDays;

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    public bool CanSave => HasChanges && !HasErrors;

    /// <summary>The saved connection differs from the one the app is connected with.</summary>
    public bool NeedsReconnect
    {
        get
        {
            var saved = _defaults.With(_settings);
            return !string.Equals(saved.ClientId, _running.ClientId, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(saved.Tenant, _running.Tenant, StringComparison.OrdinalIgnoreCase)
                || !saved.SharePointScopes.SequenceEqual(_running.SharePointScopes, StringComparer.OrdinalIgnoreCase);
        }
    }

    private string? _message;
    /// <summary>The outcome of the last save.</summary>
    public string? Message { get => _message; private set { if (Set(ref _message, value)) OnPropertyChanged(nameof(HasMessage)); } }
    public bool HasMessage => _message is not null;

    private bool _messageIsError;
    public bool MessageIsError { get => _messageIsError; private set => Set(ref _messageIsError, value); }

    private void Save()
    {
        if (!CanSave || !TrySave()) return;
        if (!NeedsReconnect) Message = "Saved.";
        else if (CanReconnect())
        {
            Message = "Saved. Reconnecting…";
            RequestReconnect?.Invoke();
        }
        else Message = "Saved. Reconnect when the restore finishes to use the new connection settings.";
    }

    /// <summary>Writes the fields to the settings file. False, with a message, if that fails.</summary>
    private bool TrySave()
    {
        var before = (_settings.ClientId, _settings.Tenant, _settings.SharePointScope, _settings.MinItems, _settings.MaxGapMinutes, _settings.LookbackDays);
        _settings.ClientId = Blank(_clientId);
        _settings.Tenant = Blank(_tenant);
        _settings.SharePointScope = ScopeToSave;
        _settings.MinItems = ParseOrNull(_minItems);
        _settings.MaxGapMinutes = ParseOrNull(_maxGap);
        _settings.LookbackDays = ParseOrNull(_lookback);
        try
        {
            _settings.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            (_settings.ClientId, _settings.Tenant, _settings.SharePointScope, _settings.MinItems, _settings.MaxGapMinutes, _settings.LookbackDays) = before;
            MessageIsError = true;
            Message = $"Couldn't save: {ex.Message}";
            Changed();
            return false;
        }

        DetectorChanged?.Invoke(_settings.Detector);
        MessageIsError = false;
        Changed();
        return true;
    }

    private void ResetDetector()
    {
        MinItems = "";
        MaxGapMinutes = "";
        LookbackDays = "";
    }

    private void Edited()
    {
        Message = null;
        Changed();
    }

    private void Changed()
    {
        foreach (var name in new[] { nameof(ClientIdError), nameof(TenantError), nameof(MinItemsError), nameof(MaxGapError),
                                     nameof(LookbackError), nameof(HasErrors), nameof(HasChanges), nameof(CanSave), nameof(NeedsReconnect),
                                     nameof(CanConnect), nameof(BrokerRedirectUri) })
            OnPropertyChanged(name);
        CommandManager.InvalidateRequerySuggested();
    }
}
