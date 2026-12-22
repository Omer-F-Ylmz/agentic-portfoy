using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using Avci.Core;

namespace Avci.Fetch;

public enum FetchFailure
{
    None,
    InvalidUrl,
    BlockedAddress,
    BlockedPort,
    RobotsDisallowed,
    DnsFailure,
    ConnectFailure,
    TlsFailure,
    Timeout,
    TooManyRedirects,
    HttpError,
    NotHtml,
    BrokenResponse,
}

public sealed record FetchResult(Uri RequestedUrl, PageSnapshot? Page, FetchFailure Failure, string? Detail = null)
{
    public bool Ok => Page is not null && Failure == FetchFailure.None;
}

/// <summary>One sub-resource fetched for a rendering browser. Redirects are returned, not followed, so the browser asks again and the new address is checked again.</summary>
public sealed record ResourceResult(Uri Url, int Status, string ContentType, IReadOnlyDictionary<string, string> Headers, byte[] Body, bool Truncated, FetchFailure Failure, string? Detail = null)
{
    public bool Ok => Failure == FetchFailure.None;
}

public sealed record FetchOptions
{
    public string ProductToken { get; init; } = "AvciBot";
    public string UserAgent { get; init; } = "AvciBot/0.1 (+https://github.com/Omer-F-Ylmz/agentic-portfoy)";
    public long MaxBytes { get; init; } = 3 * 1024 * 1024;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(8);
    public int MaxRedirects { get; init; } = 5;
    public TimeSpan PerHostDelay { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan MaxCrawlDelay { get; init; } = TimeSpan.FromSeconds(10);
    public bool RespectRobots { get; init; } = true;
    public IReadOnlySet<int> AllowedPorts { get; init; } = new HashSet<int> { 80, 443 };

    /// <summary>Test hook: lets the fetcher reach loopback fixture servers. Never set in production.</summary>
    public bool AllowLoopback { get; init; }
}

/// <summary>
/// HTTP fetcher for third-party business sites. Every connection is made to an address that was resolved and checked
/// in the connect callback (no DNS rebinding window), redirects are followed by hand and re-checked, bodies are capped,
/// robots.txt and a per-host delay are honoured.
/// </summary>
public sealed class PoliteFetcher : IDisposable
{
    private static readonly string[] HtmlTypes = ["text/html", "application/xhtml+xml"];

    private readonly FetchOptions _o;
    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, Task<RobotsTxt>> _robots = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, HostGate> _gates = new(StringComparer.Ordinal);
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve;

    public PoliteFetcher(FetchOptions? options = null, Func<string, CancellationToken, Task<IPAddress[]>>? resolver = null)
    {
        _o = options ?? new FetchOptions();
        _resolve = resolver ?? ((host, ct) => Dns.GetHostAddressesAsync(host, ct));
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            UseCookies = false,
            UseProxy = false,
            ConnectTimeout = _o.ConnectTimeout,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            MaxConnectionsPerServer = 2,
            MaxResponseHeadersLength = 64,
            ConnectCallback = ConnectAsync,
        };
        _http = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(_o.UserAgent);
        _http.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml;q=0.9,*/*;q=0.1");
        _http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("tr-TR,tr;q=0.9,en;q=0.5");
    }

    public int RequestsMade => _requests;

    private int _requests;

    public async Task<FetchResult> FetchAsync(Uri url, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (CheckUrl(url) is { } bad) return new FetchResult(url, null, bad, url.ToString());
        var sw = Stopwatch.StartNew();
        var redirects = new List<Uri>();
        var current = url;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_o.Timeout);
        try
        {
            for (var hop = 0; ; hop++)
            {
                if (_o.RespectRobots)
                {
                    var robots = await RobotsForAsync(current, timeout.Token).ConfigureAwait(false);
                    if (!robots.IsAllowed(current)) return new FetchResult(url, null, FetchFailure.RobotsDisallowed, current.ToString());
                }
                await WaitTurnAsync(current, timeout.Token).ConfigureAwait(false);
                using var request = new HttpRequestMessage(HttpMethod.Get, current);
                using var response = await SendAsync(request, current, timeout.Token).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                if (status is >= 300 and < 400 && response.Headers.Location is { } location)
                {
                    if (hop >= _o.MaxRedirects) return new FetchResult(url, null, FetchFailure.TooManyRedirects, current.ToString());
                    var next = location.IsAbsoluteUri ? location : new Uri(current, location);
                    if (CheckUrl(next) is { } badNext) return new FetchResult(url, null, badNext, next.ToString());
                    redirects.Add(next);
                    current = next;
                    continue;
                }
                var type = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? "";
                if (status is >= 200 and < 300 && !HtmlTypes.Contains(type))
                    return new FetchResult(url, null, FetchFailure.NotHtml, type);
                var (body, bytes, truncated) = await ReadLimitedAsync(response, timeout.Token).ConfigureAwait(false);
                var headers = response.Headers.Concat(response.Content.Headers)
                    .GroupBy(h => h.Key.ToLowerInvariant(), StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => string.Join(", ", g.SelectMany(h => h.Value)), StringComparer.Ordinal);
                var page = new PageSnapshot(url, current, status, type, headers, body, redirects, sw.Elapsed, bytes, truncated);
                return status is >= 200 and < 300
                    ? new FetchResult(url, page, FetchFailure.None)
                    : new FetchResult(url, page, FetchFailure.HttpError, status.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new FetchResult(url, null, FetchFailure.Timeout, current.ToString());
        }
        catch (HttpRequestException ex)
        {
            return new FetchResult(url, null, Classify(ex), ex.Message);
        }
        catch (Exception ex) when (IsBrokenResponse(ex))
        {
            return new FetchResult(url, null, FetchFailure.BrokenResponse, ex.Message);
        }
    }

    /// <summary>The server cut the body short, sent corrupt compressed data or an unusable redirect address.</summary>
    private static bool IsBrokenResponse(Exception ex) => ex is IOException or InvalidDataException or UriFormatException;

    /// <summary>
    /// Fetches one resource on behalf of a rendering browser: same address checks, connect-time IP validation and body cap as
    /// <see cref="FetchAsync(Uri, CancellationToken)"/>, but no robots lookup and no per-host delay (a browser loading an
    /// allowed page loads its scripts too), any content type, and redirects handed back to the caller.
    /// </summary>
    public async Task<ResourceResult> FetchResourceAsync(Uri url, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        var empty = new Dictionary<string, string>(StringComparer.Ordinal);
        if (CheckUrl(url) is { } bad) return new ResourceResult(url, 0, "", empty, [], false, bad, url.ToString());
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_o.Timeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using var response = await SendAsync(request, null, timeout.Token).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            var headers = response.Headers.Concat(response.Content.Headers)
                .GroupBy(h => h.Key.ToLowerInvariant(), StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => string.Join(", ", g.SelectMany(h => h.Value)), StringComparer.Ordinal);
            var type = response.Content.Headers.ContentType?.ToString() ?? "";
            var (bytes, truncated) = await ReadBytesAsync(response, timeout.Token).ConfigureAwait(false);
            return new ResourceResult(url, status, type, headers, bytes, truncated, FetchFailure.None);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ResourceResult(url, 0, "", empty, [], false, FetchFailure.Timeout, url.ToString());
        }
        catch (HttpRequestException ex)
        {
            return new ResourceResult(url, 0, "", empty, [], false, Classify(ex), ex.Message);
        }
        catch (Exception ex) when (IsBrokenResponse(ex))
        {
            return new ResourceResult(url, 0, "", empty, [], false, FetchFailure.BrokenResponse, ex.Message);
        }
    }

    /// <summary>True when robots.txt lets this product fetch the URL (always true when robots are not respected).</summary>
    public async Task<bool> RobotsAllowAsync(Uri url, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!_o.RespectRobots) return true;
        return (await RobotsForAsync(url, ct).ConfigureAwait(false)).IsAllowed(url);
    }

    public Task<FetchResult> FetchAsync(string url, CancellationToken ct = default)
    {
        var s = url.Trim();
        if (!s.Contains("://", StringComparison.Ordinal)) s = "https://" + s;
        return Uri.TryCreate(s, UriKind.Absolute, out var u)
            ? FetchAsync(u, ct)
            : Task.FromResult(new FetchResult(new Uri("about:blank"), null, FetchFailure.InvalidUrl, url));
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, Uri? turn, CancellationToken ct)
    {
        Interlocked.Increment(ref _requests);
        try
        {
            return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
        finally
        {
            // Connecting takes time too: counted from the start of the call, a slow site would be asked again sooner than promised.
            if (turn is not null) _gates.GetOrAdd(HostKey(turn), _ => new HostGate()).Touch();
        }
    }

    private FetchFailure? CheckUrl(Uri url)
    {
        if (!url.IsAbsoluteUri || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps) || string.IsNullOrEmpty(url.Host) || url.UserInfo.Length > 0)
            return FetchFailure.InvalidUrl;
        if (!_o.AllowedPorts.Contains(url.Port) && !(_o.AllowLoopback && IsLoopbackHost(url))) return FetchFailure.BlockedPort;
        if (IPAddress.TryParse(url.IdnHost.Trim('[', ']'), out var literal) && !Allowed(literal)) return FetchFailure.BlockedAddress;
        if (url.IdnHost.Equals("localhost", StringComparison.OrdinalIgnoreCase) && !_o.AllowLoopback) return FetchFailure.BlockedAddress;
        return null;
    }

    private static bool IsLoopbackHost(Uri url) =>
        url.IsLoopback || (IPAddress.TryParse(url.IdnHost.Trim('[', ']'), out var a) && IPAddress.IsLoopback(a));

    private bool Allowed(IPAddress address) => IpPolicy.IsPublic(address) || (_o.AllowLoopback && IPAddress.IsLoopback(address));

    private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var host = context.DnsEndPoint.Host;
        IPAddress[] addresses;
        if (IPAddress.TryParse(host.Trim('[', ']'), out var literal)) addresses = [literal];
        else
        {
            try
            {
                addresses = await _resolve(host, ct).ConfigureAwait(false);
            }
            catch (SocketException ex)
            {
                throw new HttpRequestException(HttpRequestError.NameResolutionError, "DNS: " + ex.SocketErrorCode, ex);
            }
        }
        if (addresses.Length == 0) throw new HttpRequestException(HttpRequestError.NameResolutionError, "DNS: kayıt yok");
        var allowed = addresses.Where(Allowed).ToArray();
        if (allowed.Length != addresses.Length)
            throw new HttpRequestException(HttpRequestError.ConnectionError, "BLOCKED: " + host + " özel ağ adresine çözülüyor");
        Exception? last = null;
        foreach (var address in allowed)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), ct).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException ex)
            {
                socket.Dispose();
                last = ex;
            }
        }
        throw new HttpRequestException(HttpRequestError.ConnectionError, "bağlanılamadı: " + host, last);
    }

    private static FetchFailure Classify(HttpRequestException ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            if (e.Message.StartsWith("BLOCKED", StringComparison.Ordinal)) return FetchFailure.BlockedAddress;
            if (e is HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } || e is SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData })
                return FetchFailure.DnsFailure;
        }
        return ex.HttpRequestError switch
        {
            HttpRequestError.NameResolutionError => FetchFailure.DnsFailure,
            HttpRequestError.SecureConnectionError => FetchFailure.TlsFailure,
            _ when ex.InnerException is AuthenticationException => FetchFailure.TlsFailure,
            _ => FetchFailure.ConnectFailure,
        };
    }

    private async Task<(string Body, long Bytes, bool Truncated)> ReadLimitedAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var (bytes, truncated) = await ReadBytesAsync(response, ct).ConfigureAwait(false);
        return (Decode(bytes, response.Content.Headers.ContentType?.CharSet), bytes.LongLength, truncated);
    }

    private async Task<(byte[] Bytes, bool Truncated)> ReadBytesAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        var truncated = false;
        while (true)
        {
            var n = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (n == 0) break;
            var room = _o.MaxBytes - buffer.Length;
            if (n > room)
            {
                buffer.Write(chunk, 0, (int)room);
                truncated = true;
                break;
            }
            buffer.Write(chunk, 0, n);
        }
        return (buffer.ToArray(), truncated);
    }

    internal static string Decode(byte[] bytes, string? charset)
    {
        var encoding = TryEncoding(charset) ?? SniffMetaCharset(bytes) ?? new UTF8Encoding(false);
        return encoding.GetString(bytes);
    }

    static PoliteFetcher() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private static Encoding? TryEncoding(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        try
        {
            return Encoding.GetEncoding(name.Trim().Trim('"', '\''));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static Encoding? SniffMetaCharset(byte[] bytes)
    {
        var head = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 2048));
        var i = head.IndexOf("charset", StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        var start = head.IndexOf('=', i);
        if (start < 0) return null;
        var value = new string(head[(start + 1)..].TrimStart(' ', '"', '\'').TakeWhile(c => char.IsLetterOrDigit(c) || c is '-' or '_').ToArray());
        return TryEncoding(value);
    }

    private Task<RobotsTxt> RobotsForAsync(Uri url, CancellationToken ct)
    {
        var key = url.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
        return _robots.GetOrAdd(key, _ => LoadRobotsAsync(new Uri(key + "/robots.txt"))).WaitAsync(ct);
    }

    private async Task<RobotsTxt> LoadRobotsAsync(Uri robotsUrl)
    {
        using var cts = new CancellationTokenSource(_o.Timeout);
        var ct = cts.Token;
        try
        {
            await WaitTurnAsync(robotsUrl, ct).ConfigureAwait(false);
            using var request = new HttpRequestMessage(HttpMethod.Get, robotsUrl);
            using var response = await SendAsync(request, robotsUrl, ct).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (status is >= 400 and < 500) return RobotsTxt.AllowAll;
            if (status >= 500) return RobotsTxt.DisallowAll;
            if (status is >= 300 and < 400) return RobotsTxt.AllowAll;
            var (body, _, _) = await ReadLimitedAsync(response, ct).ConfigureAwait(false);
            var robots = RobotsTxt.Parse(body.Length > 512 * 1024 ? body[..(512 * 1024)] : body, _o.ProductToken);
            if (robots.CrawlDelay is { } d) _gates.GetOrAdd(HostKey(robotsUrl), _ => new HostGate()).Delay = d > _o.MaxCrawlDelay ? _o.MaxCrawlDelay : d;
            return robots;
        }
        catch (OperationCanceledException)
        {
            return RobotsTxt.DisallowAll;
        }
        catch (Exception ex) when (ex is HttpRequestException || IsBrokenResponse(ex))
        {
            return RobotsTxt.AllowAll;
        }
    }

    private static string HostKey(Uri url) => url.IdnHost.ToLowerInvariant();

    private async Task WaitTurnAsync(Uri url, CancellationToken ct)
    {
        var gate = _gates.GetOrAdd(HostKey(url), _ => new HostGate());
        await gate.Lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var delay = gate.Delay ?? _o.PerHostDelay;
            while (gate.Left(delay) is { Ticks: > 0 } wait) await Task.Delay(wait, ct).ConfigureAwait(false);
            gate.Touch();
        }
        finally
        {
            gate.Lock.Release();
        }
    }

    public void Dispose()
    {
        _http.Dispose();
        foreach (var g in _gates.Values) g.Lock.Dispose();
    }

    private sealed class HostGate
    {
        public SemaphoreSlim Lock { get; } = new(1, 1);
        public TimeSpan? Delay { get; set; }

        private long _last;

        public void Touch() => Interlocked.Exchange(ref _last, System.Diagnostics.Stopwatch.GetTimestamp());

        /// <summary>A clock that someone sets back cannot make this wait longer.</summary>
        public TimeSpan Left(TimeSpan delay) => Interlocked.Read(ref _last) is var last and not 0 ? delay - System.Diagnostics.Stopwatch.GetElapsedTime(last) : TimeSpan.Zero;
    }
}
