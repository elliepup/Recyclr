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
            if ((int)response.StatusCode is not (429 or 503) || attempt >= MaxRetries) return response;

            var retryAfter = response.Headers.RetryAfter;
            var delay = retryAfter?.Delta
                ?? (retryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow : (TimeSpan?)null)
                ?? TimeSpan.FromSeconds(Math.Pow(2, attempt + 1));
            if (delay < TimeSpan.FromSeconds(1)) delay = TimeSpan.FromSeconds(1);
            if (delay > MaxDelay) delay = MaxDelay;

            response.Dispose();
            await Task.Delay(delay, ct);
        }
    }
}
