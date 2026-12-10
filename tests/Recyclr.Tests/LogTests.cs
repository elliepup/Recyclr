using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using Recyclr.Models;
using Recyclr.Services;

namespace Recyclr.Tests;

internal static class TestLogFolder
{
    /// <summary>Every test in the assembly logs to a temp folder, never the real one.</summary>
    [ModuleInitializer]
    internal static void Init() =>
        Log.FolderOverride = Path.Combine(Path.GetTempPath(), "recyclr-tests", "logs-" + Guid.NewGuid().ToString("N"));
}

public class LogTests
{
    [Fact]
    public void Lines_are_written_and_read_back()
    {
        var marker = Guid.NewGuid().ToString("N");
        Log.Info($"hello {marker}");
        Log.Error($"failed {marker}", new InvalidOperationException("outer", new ServiceException("inner", 403, "-2147024891")));

        var lines = Log.Tail(500).Where(l => l.Contains(marker)).ToList();
        Assert.Equal(2, lines.Count);
        Assert.Contains("INFO ", lines[0]);
        Assert.Contains("ERROR", lines[1]);
        Assert.Contains("InvalidOperationException: outer --> ServiceException [HTTP 403, -2147024891]: inner", lines[1]);
    }

    [Fact]
    public void Tokens_are_scrubbed()
    {
        var text = Log.Scrub("Authorization: Bearer eyJ0eXAiOi.JKV1Q.abc-_ and refresh_token=0.AAAbc%2Fd&x=1");
        Assert.DoesNotContain("eyJ0", text);
        Assert.DoesNotContain("0.AAAbc", text);
        Assert.Contains("Bearer [removed]", text);
        Assert.Contains("refresh_token=[removed]&x=1", text);
    }

    [Fact]
    public void A_multiline_message_stays_on_one_line()
    {
        var marker = Guid.NewGuid().ToString("N");
        Log.Warn($"first {marker}\nsecond");
        Assert.Contains(Log.Tail(500), l => l.Contains($"first {marker} second"));
    }

    [Fact]
    public void Request_descriptions_leave_out_arguments_and_queries()
    {
        var request = new HttpRequestMessage(HttpMethod.Get,
            "https://contoso.sharepoint.com/sites/hr/_api/web/GetFolderByServerRelativeUrl('/sites/hr/Salaries.xlsx')/Files?$top=5");
        Assert.Equal("contoso.sharepoint.com/sites/hr/_api/web/GetFolderByServerRelativeUrl(…)", ThrottlingHandler.Describe(request));
    }

    [Fact]
    public void Diagnostics_include_version_connection_and_recent_log()
    {
        var marker = Guid.NewGuid().ToString("N");
        Log.Info($"diag {marker}");
        var text = AppInfo.Diagnostics(new AppConfig { ClientId = "abc", Tenant = "contoso.onmicrosoft.com" }, "Microsoft 365");

        Assert.StartsWith($"Recyclr {AppInfo.Version}", text);
        Assert.Contains("Client ID: abc", text);
        Assert.Contains("Tenant: contoso.onmicrosoft.com", text);
        Assert.Contains("SharePoint permission: AllSites.FullControl", text);
        Assert.Contains($"diag {marker}", text);
    }

    [Theory]
    [InlineData(0, "0 items")]
    [InlineData(1, "1 item")]
    [InlineData(2, "2 items")]
    [InlineData(1234, "1,234 items")]
    public void Counts_are_pluralized(int n, string expected) =>
        Assert.Equal(expected, Format.Count(n, "item"));
}
