using System.Collections.Concurrent;
using Avci.Fetch;
using Microsoft.Playwright;

namespace Avci.Render;

public sealed record RenderOptions
{
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>Time given to scripts after the load event to add widgets and beacons.</summary>
    public TimeSpan Settle { get; init; } = TimeSpan.FromMilliseconds(1500);

    public int MaxRequests { get; init; } = 150;

    public long MaxTotalBytes { get; init; } = 8 * 1024 * 1024;

    public int MaxHtmlChars { get; init; } = 3 * 1024 * 1024;

    /// <summary>Resource types actually downloaded. Everything else (images, fonts, media, beacons) is recorded and aborted.</summary>
    public IReadOnlySet<string> Downloaded { get; init; } = new HashSet<string>(StringComparer.Ordinal) { "document", "script", "xhr", "fetch", "stylesheet" };
}

/// <param name="BudgetExhausted">The browser did not get everything a visitor's browser would: the request, byte or size budget ran out, or a script was cut short or timed out. Nothing may be claimed absent from such a page.</param>
public sealed record RenderResult(Uri Url, string? Html, IReadOnlyList<Uri> Requests, int Aborted, bool BudgetExhausted, string? Failure)
{
    public bool Ok => Html is not null && Failure is null;
}

public interface IPageRenderer
{
    Task<RenderResult> RenderAsync(Uri url, CancellationToken ct = default);
}

/// <summary>
/// Renders a page in headless Chromium without ever letting the browser touch the network itself. Every request is
/// intercepted and answered by <see cref="PoliteFetcher.FetchResourceAsync"/>, which resolves and checks the address at
/// connect time (private, loopback, link-local and metadata addresses are refused, no DNS rebinding window). As a second
/// wall the browser's own resolver maps every name to NOTFOUND and its proxy points at a closed local port, so anything
/// that escaped interception (prefetch, WebRTC, a WebSocket) has nowhere to go. WebSockets are mocked and closed,
/// service workers, downloads and pop-ups are blocked, and request count, bytes and time are capped.
/// </summary>
public sealed class PlaywrightRenderer : IPageRenderer, IAsyncDisposable
{
    private static readonly string[] LaunchArgs =
    [
        "--host-resolver-rules=MAP * ~NOTFOUND",
        "--disable-background-networking",
        "--disable-component-update",
        "--disable-domain-reliability",
        "--disable-sync",
        "--no-first-run",
        "--no-pings",
        "--force-webrtc-ip-handling-policy=disable_non_proxied_udp",
        "--webrtc-ip-handling-policy=disable_non_proxied_udp",
        "--js-flags=--max-old-space-size=512",
    ];

    /// <summary>Closing a page or context may never hold up the batch, whatever its script is doing.</summary>
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(10);

    private static readonly HashSet<string> DroppedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "content-encoding", "content-length", "transfer-encoding", "set-cookie", "connection", "keep-alive", "alt-svc",
        "strict-transport-security", "public-key-pins", "link",
    };

    private readonly IPlaywright _playwright;
    private readonly IBrowser _browser;
    private readonly PoliteFetcher _fetcher;
    private readonly RenderOptions _o;
    private readonly string _userAgent;

    private PlaywrightRenderer(IPlaywright playwright, IBrowser browser, PoliteFetcher fetcher, RenderOptions options, string userAgent)
    {
        _playwright = playwright;
        _browser = browser;
        _fetcher = fetcher;
        _o = options;
        _userAgent = userAgent;
    }

    /// <summary>Starts Chromium, or returns null with the reason when it is not installed or cannot start.</summary>
    public static async Task<(PlaywrightRenderer? Renderer, string? Error)> TryCreateAsync(PoliteFetcher fetcher, RenderOptions? options = null, string userAgent = "AvciBot/0.1 (+https://github.com/Omer-F-Ylmz/agentic-portfoy)")
    {
        ArgumentNullException.ThrowIfNull(fetcher);
        IPlaywright? playwright = null;
        try
        {
            playwright = await Playwright.CreateAsync().ConfigureAwait(false);
            var browser = await playwright.Chromium.LaunchAsync(new()
            {
                Headless = true,
                Args = LaunchArgs,
                Proxy = new() { Server = "http://127.0.0.1:9" },
                Timeout = 30_000,
            }).ConfigureAwait(false);
            return (new PlaywrightRenderer(playwright, browser, fetcher, options ?? new RenderOptions(), userAgent), null);
        }
        catch (PlaywrightException ex)
        {
            playwright?.Dispose();
            return (null, ex.Message.Split('\n')[0]);
        }
    }

    public async Task<RenderResult> RenderAsync(Uri url, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps) return new RenderResult(url, null, [], 0, false, "geçersiz adres");
        if (!await _fetcher.RobotsAllowAsync(url, ct).ConfigureAwait(false)) return new RenderResult(url, null, [], 0, false, "robots.txt izin vermiyor");

        var requests = new ConcurrentQueue<Uri>();
        var aborted = 0;
        var count = 0;
        long bytes = 0;
        var exhausted = false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_o.Timeout);

        IBrowserContext context;
        try
        {
            context = await _browser.NewContextAsync(new()
            {
                UserAgent = _userAgent + " render",
                JavaScriptEnabled = true,
                ServiceWorkers = ServiceWorkerPolicy.Block,
                AcceptDownloads = false,
                Locale = "tr-TR",
                ViewportSize = new() { Width = 1280, Height = 900 },
            }).ConfigureAwait(false);
        }
        catch (PlaywrightException ex)
        {
            return new RenderResult(url, null, [], 0, false, "tarayıcı kullanılamıyor: " + ex.Message.Split('\n')[0]);
        }

        try
        {
            return await RenderInAsync(context).ConfigureAwait(false);
        }
        catch (PlaywrightException ex)
        {
            return new RenderResult(url, null, [.. requests], aborted, true, "tarayıcı kapandı: " + ex.Message.Split('\n')[0]);
        }
        finally
        {
            try
            {
                await context.CloseAsync().WaitAsync(CloseTimeout, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
            {
            }
        }

        async Task<RenderResult> RenderInAsync(IBrowserContext context)
        {
            await context.RouteWebSocketAsync(new System.Text.RegularExpressions.Regex(".*"), ws => { _ = ws.CloseAsync(); }).ConfigureAwait(false);
            await context.RouteAsync("**/*", async route =>
            {
                var request = route.Request;
                if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var target) || (target.Scheme != Uri.UriSchemeHttp && target.Scheme != Uri.UriSchemeHttps))
                {
                    Interlocked.Increment(ref aborted);
                    await SafeAbort(route).ConfigureAwait(false);
                    return;
                }
                if (requests.Count < 500) requests.Enqueue(target);
                if (request.Method != "GET" || !_o.Downloaded.Contains(request.ResourceType) || timeout.IsCancellationRequested)
                {
                    Interlocked.Increment(ref aborted);
                    await SafeAbort(route).ConfigureAwait(false);
                    return;
                }
                if (Interlocked.Increment(ref count) > _o.MaxRequests || Interlocked.Read(ref bytes) > _o.MaxTotalBytes)
                {
                    exhausted = true;
                    Interlocked.Increment(ref aborted);
                    await SafeAbort(route).ConfigureAwait(false);
                    return;
                }
                ResourceResult r;
                try
                {
                    r = await _fetcher.FetchResourceAsync(target, timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    Interlocked.Increment(ref aborted);
                    await SafeAbort(route).ConfigureAwait(false);
                    return;
                }
                if (!r.Ok)
                {
                    if (request.ResourceType is "script" or "document" && r.Failure is not (FetchFailure.DnsFailure or FetchFailure.BlockedAddress)) exhausted = true;
                    if (r.Failure is FetchFailure.Timeout or FetchFailure.BrokenResponse) exhausted = true;
                    Interlocked.Increment(ref aborted);
                    await SafeAbort(route).ConfigureAwait(false);
                    return;
                }
                if (r.Truncated || (request.ResourceType == "script" && r.Status is 401 or 403 or 429 or >= 500)) exhausted = true;
                Interlocked.Add(ref bytes, r.Body.LongLength);
                var headers = r.Headers.Where(h => !DroppedHeaders.Contains(h.Key)).ToDictionary(h => h.Key, h => h.Value, StringComparer.OrdinalIgnoreCase);
                try
                {
                    await route.FulfillAsync(new() { Status = r.Status, Headers = headers, BodyBytes = r.Body }).ConfigureAwait(false);
                }
                catch (PlaywrightException)
                {
                }
            }).ConfigureAwait(false);

            var page = await context.NewPageAsync().ConfigureAwait(false);
            context.Page += (_, popup) => { if (popup != page) _ = popup.CloseAsync(); };
            try
            {
                var remaining = (float)_o.Timeout.TotalMilliseconds;
                await page.GotoAsync(url.ToString(), new() { WaitUntil = WaitUntilState.Load, Timeout = remaining }).ConfigureAwait(false);
                await Task.Delay(_o.Settle, timeout.Token).ConfigureAwait(false);
                var size = await page.EvaluateAsync<double>("() => document.documentElement ? document.documentElement.innerHTML.length : 0").WaitAsync(timeout.Token).ConfigureAwait(false);
                if (size > _o.MaxHtmlChars * 4d) return new RenderResult(url, null, [.. requests], aborted, true, "çizilen sayfa çok büyük");
                var html = await page.ContentAsync().WaitAsync(timeout.Token).ConfigureAwait(false);
                if (html.Length > _o.MaxHtmlChars)
                {
                    html = html[.._o.MaxHtmlChars];
                    exhausted = true;
                }
                if (!Uri.TryCreate(page.Url, UriKind.Absolute, out var final) || (final.Scheme != Uri.UriSchemeHttp && final.Scheme != Uri.UriSchemeHttps))
                    return new RenderResult(url, null, [.. requests], aborted, exhausted, "sayfa başka bir adrese geçti");
                return new RenderResult(final, html, [.. requests], aborted, exhausted, null);
            }
            catch (Exception ex) when (ex is PlaywrightException or TimeoutException or OperationCanceledException)
            {
                if (ct.IsCancellationRequested) throw;
                return new RenderResult(url, null, [.. requests], aborted, exhausted, ex is OperationCanceledException ? "zaman aşımı" : ex.Message.Split('\n')[0]);
            }
        }
    }

    private static async Task SafeAbort(IRoute route)
    {
        try
        {
            await route.AbortAsync("blockedbyclient").ConfigureAwait(false);
        }
        catch (PlaywrightException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _browser.DisposeAsync().ConfigureAwait(false);
        _playwright.Dispose();
    }
}
