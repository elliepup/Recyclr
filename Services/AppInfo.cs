using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace Recyclr.Services;

/// <summary>Version and environment, for Settings, the log and the diagnostics text.</summary>
public static class AppInfo
{
    private static readonly string Informational =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

    /// <summary>"0.9.0".</summary>
    public static string Version => Informational.Split('+')[0];

    /// <summary>The commit it was built from, shortened, when the build knew it.</summary>
    public static string? Commit => Informational.Split('+') is [_, var sha, ..] ? sha[..Math.Min(7, sha.Length)] : null;

    /// <summary>"0.9.0 (5337e2f)".</summary>
    public static string VersionText => Commit is { } c ? $"{Version} ({c})" : Version;

    public static string Environment =>
        $"{RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}, {RuntimeInformation.FrameworkDescription}";

    /// <summary>What to send when reporting a problem: version, environment, connection settings, recent log.</summary>
    public static string Diagnostics(AppConfig config, string mode, int logLines = 200)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Recyclr {VersionText}");
        sb.AppendLine($"Generated: {DateTime.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"Windows: {Environment}");
        sb.AppendLine($"Mode: {mode}");
        sb.AppendLine($"Client ID: {(string.IsNullOrWhiteSpace(config.ClientId) ? "(not set)" : config.ClientId)}");
        sb.AppendLine($"Tenant: {config.Tenant}");
        sb.AppendLine($"SharePoint permission: {string.Join(", ", config.SharePointScopes)}");
        sb.AppendLine($"Settings file: {(System.IO.File.Exists(UserSettings.DefaultPath) ? "yes" : "no")}");
        sb.AppendLine();
        sb.AppendLine($"--- Recent log ({Log.Folder}) ---");
        var lines = Log.Tail(logLines);
        if (lines.Count == 0) sb.AppendLine("(empty)");
        foreach (var line in lines) sb.AppendLine(line);
        return sb.ToString();
    }
}
