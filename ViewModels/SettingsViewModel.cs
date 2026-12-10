using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Input;
using Recyclr.Infrastructure;
using Recyclr.Services;

namespace Recyclr.ViewModels;

/// <summary>
/// The Settings page. Fields are text as typed; blank means "use the default". Connection
/// changes take effect on the next start (the sign-in client is built at startup); detector
/// changes apply as soon as they are saved.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    public const string WriteScope = "AllSites.Write";
    public const string ManageScope = "AllSites.Manage";

    private readonly UserSettings _settings;
    private readonly AppConfig _defaults;
    private readonly AppConfig _running;

    /// <param name="settings">Where changes are saved.</param>
    /// <param name="defaults">The appsettings files alone: what blank fields fall back to.</param>
    /// <param name="running">What this run of the app started with, to tell when a restart is needed.</param>
    public SettingsViewModel(UserSettings settings, AppConfig defaults, AppConfig running)
    {
        _settings = settings;
        _defaults = defaults;
        _running = running;
        SaveCommand = new RelayCommand(Save, () => CanSave);
        ResetDetectorCommand = new RelayCommand(ResetDetector);
        RestartCommand = new RelayCommand(() => RequestRestart?.Invoke(), () => NeedsRestart && CanRestart());
        OpenDataFolderCommand = new RelayCommand(() => OpenFolder?.Invoke(AppPaths.Data));
        LoadFields();
    }

    /// <summary>Raised after a save, with the detector thresholds now in force.</summary>
    public event Action<DetectorOptions>? DetectorChanged;

    /// <summary>Set by the window: restarts the app.</summary>
    public Action? RequestRestart { get; set; }
    /// <summary>Set by the main view model: no restart in the middle of a restore.</summary>
    public Func<bool> CanRestart { get; set; } = () => true;
    /// <summary>Set by the window: opens a folder in Explorer.</summary>
    public Action<string>? OpenFolder { get; set; }

    public RelayCommand SaveCommand { get; }
    public RelayCommand ResetDetectorCommand { get; }
    public RelayCommand RestartCommand { get; }
    public RelayCommand OpenDataFolderCommand { get; }

    public DetectorOptions Detector => _settings.Detector;
    public string DataFolder => AppPaths.Data;

    // ---------------------------------------------------------------- what's running

    public string ModeText => _running.IsDemo
        ? string.IsNullOrWhiteSpace(_running.ClientId)
            ? "Running on sample data. Enter a client ID and restart to connect to Microsoft 365."
            : "Running on sample data because RECYCLR_DEMO=1 is set."
        : $"Connected with client ID {_running.ClientId}, tenant {_running.Tenant}, {_running.SharePointScopes.FirstOrDefault()}.";

    // ---------------------------------------------------------------- fields

    private string _clientId = "";
    public string ClientId { get => _clientId; set { if (Set(ref _clientId, value)) Edited(); } }

    private string _tenant = "";
    public string Tenant { get => _tenant; set { if (Set(ref _tenant, value)) Edited(); } }

    private bool _useManage;
    public bool UseWriteScope { get => !_useManage; set { if (value) SetScope(manage: false); } }
    public bool UseManageScope { get => _useManage; set { if (value) SetScope(manage: true); } }

    private void SetScope(bool manage)
    {
        if (_useManage == manage) return;
        _useManage = manage;
        OnPropertyChanged(nameof(UseWriteScope));
        OnPropertyChanged(nameof(UseManageScope));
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
        _useManage = string.Equals(scope, ManageScope, StringComparison.OrdinalIgnoreCase);
        _minItems = _settings.MinItems?.ToString(CultureInfo.CurrentCulture) ?? "";
        _maxGap = _settings.MaxGapMinutes?.ToString(CultureInfo.CurrentCulture) ?? "";
        _lookback = _settings.LookbackDays?.ToString(CultureInfo.CurrentCulture) ?? "";
        foreach (var name in new[] { nameof(ClientId), nameof(Tenant), nameof(UseWriteScope), nameof(UseManageScope),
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
        string.Equals(_useManage ? ManageScope : WriteScope, _defaults.SharePointScopes.FirstOrDefault(), StringComparison.OrdinalIgnoreCase)
            ? null : _useManage ? ManageScope : WriteScope;

    public bool HasChanges =>
        Blank(_clientId) != Blank(_settings.ClientId) ||
        Blank(_tenant) != Blank(_settings.Tenant) ||
        ScopeToSave != Blank(_settings.SharePointScope) ||
        ParseOrNull(_minItems) != _settings.MinItems ||
        ParseOrNull(_maxGap) != _settings.MaxGapMinutes ||
        ParseOrNull(_lookback) != _settings.LookbackDays;

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    public bool CanSave => HasChanges && !HasErrors;

    /// <summary>The saved connection differs from the one this run started with.</summary>
    public bool NeedsRestart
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
        if (!CanSave) return;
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
            return;
        }

        DetectorChanged?.Invoke(_settings.Detector);
        MessageIsError = false;
        Message = NeedsRestart ? "Saved. Restart Recyclr to use the new connection settings." : "Saved.";
        Changed();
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
                                     nameof(LookbackError), nameof(HasErrors), nameof(HasChanges), nameof(CanSave), nameof(NeedsRestart) })
            OnPropertyChanged(name);
        CommandManager.InvalidateRequerySuggested();
    }
}
