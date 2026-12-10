using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Recyclr.Services;

/// <summary>
/// appsettings.json, overlaid by appsettings.Local.json (git-ignored) when present, then by
/// what the user saved in Settings (<see cref="UserSettings"/>).
/// With no ClientId, or with RECYCLR_DEMO=1, the app runs on sample data.
/// </summary>
public sealed class AppConfig
{
    public string ClientId { get; set; } = "";
    public string Tenant { get; set; } = "organizations";
    public string[] SharePointScopes { get; set; } = ["AllSites.FullControl"];

    public bool IsDemo =>
        string.IsNullOrWhiteSpace(ClientId) || Environment.GetEnvironmentVariable("RECYCLR_DEMO") == "1";

    /// <summary>The app's files plus the user's saved settings: what the app runs with.</summary>
    public static AppConfig Load() => LoadFiles().With(UserSettings.Load());

    /// <summary>A copy with the user's non-blank overrides applied.</summary>
    public AppConfig With(UserSettings user) => new()
    {
        ClientId = string.IsNullOrWhiteSpace(user.ClientId) ? ClientId : user.ClientId.Trim(),
        Tenant = string.IsNullOrWhiteSpace(user.Tenant) ? Tenant : user.Tenant.Trim(),
        SharePointScopes = string.IsNullOrWhiteSpace(user.SharePointScope) ? SharePointScopes : [user.SharePointScope.Trim()],
    };

    /// <summary>appsettings.json and appsettings.Local.json only: the defaults Settings falls back to.</summary>
    public static AppConfig LoadFiles()
    {
        var config = new AppConfig();
        foreach (var name in new[] { "appsettings.json", "appsettings.Local.json" })
        {
            var path = Path.Combine(AppContext.BaseDirectory, name);
            if (!File.Exists(path)) continue;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            if (root.TryGetProperty("ClientId", out var id) && id.GetString() is { Length: > 0 } c) config.ClientId = c;
            if (root.TryGetProperty("Tenant", out var t) && t.GetString() is { Length: > 0 } tn) config.Tenant = tn;
            if (root.TryGetProperty("SharePointScopes", out var s) && s.ValueKind == JsonValueKind.Array)
                config.SharePointScopes = s.EnumerateArray().Select(e => e.GetString()!).Where(e => e is { Length: > 0 }).ToArray();
        }
        return config;
    }
}

public static class AppPaths
{
    public static string Data
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Recyclr");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }
}

/// <summary>
/// What the user changed on the Settings page, in %LOCALAPPDATA%\Recyclr\settings.json.
/// Null or blank means "use the default" (appsettings files, or the built-in detector values).
/// </summary>
public sealed class UserSettings
{
    public string? ClientId { get; set; }
    public string? Tenant { get; set; }
    /// <summary>"AllSites.FullControl" (the default), "AllSites.Manage" or "AllSites.Write".</summary>
    public string? SharePointScope { get; set; }
    public int? MinItems { get; set; }
    public int? MaxGapMinutes { get; set; }
    public int? LookbackDays { get; set; }

    [JsonIgnore] public string? FilePath { get; private set; }

    public static string DefaultPath => Path.Combine(AppPaths.Data, "settings.json");

    [JsonIgnore]
    public DetectorOptions Detector => new(
        MinItems ?? DetectorOptions.Default.MinItems,
        MaxGapMinutes ?? DetectorOptions.Default.MaxGapMinutes,
        LookbackDays ?? DetectorOptions.Default.LookbackDays);

    /// <summary>A missing or unreadable file gives empty settings rather than a failed start.</summary>
    public static UserSettings Load(string? path = null)
    {
        path ??= DefaultPath;
        UserSettings? settings = null;
        try { if (File.Exists(path)) settings = JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(path)); }
        catch (Exception ex) when (ex is JsonException or IOException) { }
        settings ??= new UserSettings();
        settings.FilePath = path;
        return settings;
    }

    /// <summary>Throws on I/O errors so the Settings page can say the save failed.</summary>
    public void Save()
    {
        if (FilePath is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}

/// <summary>Small bits of state kept between launches. Demo and live keep separate files.</summary>
public sealed class AppState
{
    public string? LastSiteUrl { get; set; }
    public string? LastSiteTitle { get; set; }
    public bool SignedOut { get; set; }

    private string _path = "";

    public static AppState Load(bool demo)
    {
        var path = Path.Combine(AppPaths.Data, demo ? "state.demo.json" : "state.json");
        AppState? state = null;
        try { if (File.Exists(path)) state = JsonSerializer.Deserialize<AppState>(File.ReadAllText(path)); }
        catch (JsonException) { /* corrupt state is not worth failing over */ }
        state ??= new AppState();
        state._path = path;
        return state;
    }

    public void Save()
    {
        try { File.WriteAllText(_path, JsonSerializer.Serialize(this)); }
        catch (IOException) { }
    }
}
