using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Threading;
using Recyclr.Models;

namespace Recyclr.Tests;

internal static class TestData
{
    public static readonly Person Jamie = new("Jamie Chen", "JC", Brushes.LightBlue, Brushes.DarkBlue);
    public static readonly Person Priya = new("Priya Natarajan", "PN", Brushes.Pink, Brushes.DarkRed);

    public static RecycleItem Item(
        string name = "file.txt", string location = "/Shared Documents", Person? by = null,
        DateTime? at = null, bool folder = false, string id = "", long size = 100) => new()
    {
        Id = id,
        Name = name,
        Location = location,
        DeletedBy = by ?? Jamie,
        DeletedAt = at ?? new DateTime(2026, 12, 1, 9, 0, 0),
        Kind = folder ? FileKind.Folder : FileKind.FromName(name),
        IsFolder = folder,
        SizeBytes = folder ? 0 : size,
    };

    /// <summary>Items with ids "1".."n", deleted a second apart.</summary>
    public static List<RecycleItem> Items(int n) =>
        Enumerable.Range(1, n)
            .Select(i => Item($"File {i}.txt", id: i.ToString(), at: new DateTime(2026, 12, 1, 9, 0, 0).AddSeconds(i)))
            .ToList();
}

/// <summary>An HTTP handler that records each request and answers from a function.</summary>
internal sealed class FakeHandler(Func<FakeHandler.Request, HttpResponseMessage> respond) : HttpMessageHandler
{
    public sealed record Request(HttpMethod Method, string Url, string? Body);

    public List<Request> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
        var r = new Request(request.Method, Uri.UnescapeDataString(request.RequestUri!.ToString()), body);
        lock (Requests) Requests.Add(r);
        return respond(r);
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage SharePointError(HttpStatusCode status, string message, string code = "-1, Microsoft.SharePoint.SPException") =>
        Json(System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["odata.error"] = new { code, message = new { lang = "en-US", value = message } },
        }), status);
}

/// <summary>
/// Runs a test on its own STA thread with a WPF dispatcher, so the view model's timers,
/// collection views and async continuations behave as they do in the app.
/// </summary>
internal static class Ui
{
    public static void Run(Func<Task> test)
    {
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.InvokeAsync(async () =>
            {
                try { await test(); }
                catch (Exception ex) { error = ExceptionDispatchInfo.Capture(ex); }
                finally { dispatcher.InvokeShutdown(); }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(30))) throw new TimeoutException("UI test didn't finish in 30 s.");
        error?.Throw();
    }

    public static async Task WaitUntil(Func<bool> condition, string what, int timeoutMs = 5000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs) throw new TimeoutException($"Timed out waiting for: {what}");
            await Task.Delay(10);
        }
    }
}
