using System.IO;
using System.Text.Json;

namespace Recyclr.Services;

/// <summary>
/// appsettings.json, overlaid by appsettings.Local.json (git-ignored) when present.
/// With no ClientId, or with RECYCLR_DEMO=1, the app runs on sample data.
/// </summary>
public sealed class AppConfig
{
    public string ClientId { get; set; } = "";
    public string Tenant { get; set; } = "organizations";
    public string[] SharePointScopes { get; set; } = ["AllSites.Write"];

    public bool IsDemo =>
        string.IsNullOrWhiteSpace(ClientId) || Environment.GetEnvironmentVariable("RECYCLR_DEMO") == "1";

    public static AppConfig Load()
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
