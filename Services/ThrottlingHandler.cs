using System.Net.Http;

namespace Recyclr.Services;

/// <summary>
/// Retries 429 and 503 responses, honouring Retry-After as SharePoint Online asks.
/// Request content must be re-readable (StringContent is).
/// </summary>
public sealed class ThrottlingHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    private const int MaxRetries = 6;
    private static readonly TimeSpan MaxDelay = TimeSpan.FromMinutes(2);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            var response = await base.SendAsync(request, ct);
            if ((int)response.StatusCode is not (429 or 503) || attempt >= MaxRetries)
            {
                if (!response.IsSuccessStatusCode)
                    Log.Warn($"HTTP {(int)response.StatusCode} {request.Method} {Describe(request)}");
                return response;
            }

            var retryAfter = response.Headers.RetryAfter;
            var delay = retryAfter?.Delta
                ?? (retryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow : (TimeSpan?)null)
                ?? TimeSpan.FromSeconds(Math.Pow(2, attempt + 1));
            if (delay < TimeSpan.FromSeconds(1)) delay = TimeSpan.FromSeconds(1);
            if (delay > MaxDelay) delay = MaxDelay;

            Log.Warn($"Throttled (HTTP {(int)response.StatusCode}) on {request.Method} {Describe(request)}; " +
                     $"waiting {delay.TotalSeconds:0}s, retry {attempt + 1} of {MaxRetries}");
            response.Dispose();
            await Task.Delay(delay, ct);
        }
    }

    /// <summary>Host and API path, without arguments (which can hold file names) or the query.</summary>
    internal static string Describe(HttpRequestMessage request)
    {
        if (request.RequestUri is not { } uri) return "";
        var path = uri.AbsolutePath;
        var paren = path.IndexOf('(');
        if (paren >= 0) path = path[..paren] + "(…)";
        return uri.Host + path;
    }
}
