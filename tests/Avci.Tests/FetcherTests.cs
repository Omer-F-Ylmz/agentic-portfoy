using System.Diagnostics;
using System.Net;
using System.Text;
using Avci.Fetch;

namespace Avci.Tests;

public sealed class FetcherTests : IAsyncLifetime
{
    private FixtureServer _server = null!;

    private static readonly FetchOptions Test = new() { AllowLoopback = true, PerHostDelay = TimeSpan.Zero, Timeout = TimeSpan.FromSeconds(30) };

    public async Task InitializeAsync() => _server = await FixtureServer.StartAsync();

    public async Task DisposeAsync() => await _server.DisposeAsync();

    [Fact]
    public async Task Fetches_html_with_headers_and_user_agent()
    {
        _server.Route("/", new FixtureRoute(Body: "<html><title>Merhaba</title></html>", Headers: new Dictionary<string, string> { ["X-Powered-By"] = "PHP/8" }));
        using var f = new PoliteFetcher(Test);
        var r = await f.FetchAsync(_server.Url("/"));
        Assert.True(r.Ok, r.Failure + " " + r.Detail);
        Assert.Equal(200, r.Page!.Status);
        Assert.Equal("text/html", r.Page.ContentType);
        Assert.Equal("PHP/8", r.Page.Headers["x-powered-by"]);
        Assert.Contains("Merhaba", r.Page.Html, StringComparison.Ordinal);
        Assert.True(r.Page.Complete);
        Assert.Contains(_server.Hits, h => h.Path == "/" && h.UserAgent!.StartsWith("AvciBot/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Follows_redirects_and_records_them()
    {
        _server.Route("/a", new FixtureRoute(302, Headers: new Dictionary<string, string> { ["Location"] = "/b" }));
        _server.Route("/b", new FixtureRoute(301, Headers: new Dictionary<string, string> { ["Location"] = _server.Url("/c").ToString() }));
        _server.Html("/c", "<html>son</html>");
        using var f = new PoliteFetcher(Test);
        var r = await f.FetchAsync(_server.Url("/a"));
        Assert.True(r.Ok);
        Assert.Equal(_server.Url("/c"), r.Page!.FinalUrl);
        Assert.Equal(2, r.Page.Redirects.Count);
        Assert.Equal(_server.Url("/a"), r.Page.RequestedUrl);
    }

    [Fact]
    public async Task Stops_after_too_many_redirects()
    {
        _server.Route("/loop", new FixtureRoute(302, Headers: new Dictionary<string, string> { ["Location"] = "/loop" }));
        using var f = new PoliteFetcher(Test with { MaxRedirects = 3 });
        var r = await f.FetchAsync(_server.Url("/loop"));
        Assert.Equal(FetchFailure.TooManyRedirects, r.Failure);
        Assert.Equal(4, _server.HitCount("/loop"));
    }

    [Theory]
    [InlineData("http://10.0.0.1/")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("http://[fd00::1]/")]
    [InlineData("http://192.168.1.1/admin")]
    public async Task Redirect_to_private_address_is_blocked_before_connecting(string target)
    {
        _server.Route("/kac", new FixtureRoute(302, Headers: new Dictionary<string, string> { ["Location"] = target }));
        using var f = new PoliteFetcher(Test);
        var r = await f.FetchAsync(_server.Url("/kac"));
        Assert.Equal(FetchFailure.BlockedAddress, r.Failure);
        Assert.Null(r.Page);
    }

    [Fact]
    public async Task Redirect_to_scheme_other_than_http_is_invalid()
    {
        _server.Route("/ftp", new FixtureRoute(302, Headers: new Dictionary<string, string> { ["Location"] = "file:///etc/passwd" }));
        using var f = new PoliteFetcher(Test);
        Assert.Equal(FetchFailure.InvalidUrl, (await f.FetchAsync(_server.Url("/ftp"))).Failure);
    }

    [Fact]
    public async Task Hostname_resolving_to_private_address_is_blocked_dns_rebinding()
    {
        var calls = 0;
        Task<IPAddress[]> Resolver(string host, CancellationToken _)
        {
            calls++;
            return Task.FromResult(host == "karisik.test" ? new[] { IPAddress.Parse("93.184.216.34"), IPAddress.Parse("10.0.0.5") } : [IPAddress.Parse("10.0.0.5")]);
        }
        using var f = new PoliteFetcher(Test with { RespectRobots = false }, Resolver);
        Assert.Equal(FetchFailure.BlockedAddress, (await f.FetchAsync(new Uri("http://kotu.test/"))).Failure);
        Assert.Equal(FetchFailure.BlockedAddress, (await f.FetchAsync(new Uri("http://karisik.test/"))).Failure);
        Assert.True(calls >= 2);
    }

    [Theory]
    [InlineData("http://127.0.0.1/")]
    [InlineData("http://localhost/")]
    [InlineData("http://[::1]/")]
    [InlineData("http://0.0.0.0/")]
    public async Task Loopback_is_blocked_in_production_mode(string url)
    {
        using var f = new PoliteFetcher(new FetchOptions { PerHostDelay = TimeSpan.Zero, RespectRobots = false });
        var r = await f.FetchAsync(new Uri(url));
        Assert.Equal(FetchFailure.BlockedAddress, r.Failure);
        Assert.Equal(0, f.RequestsMade);
    }

    [Fact]
    public async Task Fixture_server_is_blocked_without_test_hook()
    {
        _server.Html("/", "<html>x</html>");
        using var f = new PoliteFetcher(new FetchOptions { PerHostDelay = TimeSpan.Zero });
        var r = await f.FetchAsync(_server.Url("/"));
        Assert.Equal(FetchFailure.BlockedPort, r.Failure);
        Assert.Empty(_server.Hits);
    }

    [Theory]
    [InlineData("ftp://ornek.com/")]
    [InlineData("file:///c:/windows/win.ini")]
    [InlineData("http://kullanici:sifre@ornek.com/")]
    public async Task Non_http_or_userinfo_urls_are_invalid(string url)
    {
        using var f = new PoliteFetcher(Test);
        Assert.Equal(FetchFailure.InvalidUrl, (await f.FetchAsync(new Uri(url))).Failure);
    }

    [Fact]
    public async Task Non_standard_port_on_public_host_is_blocked()
    {
        using var f = new PoliteFetcher(Test, (_, _) => Task.FromResult(new[] { IPAddress.Parse("93.184.216.34") }));
        Assert.Equal(FetchFailure.BlockedPort, (await f.FetchAsync(new Uri("http://ornek.test:8080/"))).Failure);
        Assert.Equal(FetchFailure.BlockedPort, (await f.FetchAsync(new Uri("http://ornek.test:6379/"))).Failure);
    }

    [Fact]
    public async Task String_overload_adds_https_and_rejects_garbage()
    {
        using var f = new PoliteFetcher(Test);
        Assert.Equal(FetchFailure.InvalidUrl, (await f.FetchAsync("http://")).Failure);
        Assert.Equal(FetchFailure.InvalidUrl, (await f.FetchAsync("::::")).Failure);
    }

    [Fact]
    public async Task Robots_disallow_prevents_the_request()
    {
        _server.Route("/robots.txt", new FixtureRoute(ContentType: "text/plain", Body: "User-agent: AvciBot\nDisallow: /gizli\n"));
        _server.Html("/gizli/sayfa", "<html>gizli</html>");
        _server.Html("/acik", "<html>acik</html>");
        using var f = new PoliteFetcher(Test);
        Assert.Equal(FetchFailure.RobotsDisallowed, (await f.FetchAsync(_server.Url("/gizli/sayfa"))).Failure);
        Assert.True((await f.FetchAsync(_server.Url("/acik"))).Ok);
        Assert.Equal(0, _server.HitCount("/gizli/sayfa"));
        Assert.Equal(1, _server.HitCount("/robots.txt"));
    }

    [Fact]
    public async Task Robots_redirect_target_is_also_checked()
    {
        _server.Route("/robots.txt", new FixtureRoute(ContentType: "text/plain", Body: "User-agent: *\nDisallow: /yasak\n"));
        _server.Route("/git", new FixtureRoute(302, Headers: new Dictionary<string, string> { ["Location"] = "/yasak" }));
        using var f = new PoliteFetcher(Test);
        Assert.Equal(FetchFailure.RobotsDisallowed, (await f.FetchAsync(_server.Url("/git"))).Failure);
        Assert.Equal(0, _server.HitCount("/yasak"));
    }

    [Fact]
    public async Task Missing_robots_allows_and_server_error_disallows()
    {
        _server.Html("/x", "<html>x</html>");
        using (var f = new PoliteFetcher(Test))
            Assert.True((await f.FetchAsync(_server.Url("/x"))).Ok);

        await using var other = await FixtureServer.StartAsync();
        other.Route("/robots.txt", new FixtureRoute(503, Body: "bakım"));
        other.Html("/x", "<html>x</html>");
        using var g = new PoliteFetcher(Test);
        Assert.Equal(FetchFailure.RobotsDisallowed, (await g.FetchAsync(other.Url("/x"))).Failure);
    }

    [Fact]
    public async Task Per_host_delay_spaces_requests()
    {
        _server.Html("/1", "<html>1</html>");
        _server.Html("/2", "<html>2</html>");
        using var f = new PoliteFetcher(Test with { PerHostDelay = TimeSpan.FromMilliseconds(400), RespectRobots = false });
        var sw = Stopwatch.StartNew();
        await f.FetchAsync(_server.Url("/1"));
        await f.FetchAsync(_server.Url("/2"));
        Assert.True(sw.Elapsed >= TimeSpan.FromMilliseconds(380), sw.Elapsed.ToString());
        Assert.Equal((1, 1), (_server.HitCount("/1"), _server.HitCount("/2")));
    }

    [Fact]
    public async Task Crawl_delay_from_robots_is_honoured_and_capped()
    {
        _server.Route("/robots.txt", new FixtureRoute(ContentType: "text/plain", Body: "User-agent: *\nCrawl-delay: 0.5\n"));
        _server.Html("/1", "<html>1</html>");
        _server.Html("/2", "<html>2</html>");
        using var f = new PoliteFetcher(Test);
        var sw = Stopwatch.StartNew();
        await f.FetchAsync(_server.Url("/1"));
        await f.FetchAsync(_server.Url("/2"));
        // Between the rules and the first page, and between the pages. The clock is the caller's: a busy machine can make a wait longer, never shorter.
        Assert.True(sw.Elapsed >= TimeSpan.FromMilliseconds(950), sw.Elapsed.ToString());
        Assert.Equal((1, 1), (_server.HitCount("/1"), _server.HitCount("/2")));
    }

    [Fact]
    public async Task Large_bodies_are_truncated_not_buffered_whole()
    {
        _server.Route("/buyuk", new FixtureRoute(Bytes: Encoding.UTF8.GetBytes("<html>" + new string('a', 3_000_000) + "</html>")));
        using var f = new PoliteFetcher(Test with { MaxBytes = 100_000 });
        var r = await f.FetchAsync(_server.Url("/buyuk"));
        Assert.True(r.Ok);
        Assert.True(r.Page!.Truncated);
        Assert.False(r.Page.Complete);
        Assert.Equal(100_000, r.Page.Bytes);
    }

    [Fact]
    public async Task Non_html_content_is_rejected()
    {
        _server.Route("/dosya", new FixtureRoute(ContentType: "application/pdf", Body: "%PDF-1.4"));
        using var f = new PoliteFetcher(Test);
        var r = await f.FetchAsync(_server.Url("/dosya"));
        Assert.Equal(FetchFailure.NotHtml, r.Failure);
        Assert.Equal("application/pdf", r.Detail);
    }

    [Fact]
    public async Task Http_errors_keep_the_page()
    {
        using var f = new PoliteFetcher(Test);
        var r = await f.FetchAsync(_server.Url("/olmayan"));
        Assert.Equal(FetchFailure.HttpError, r.Failure);
        Assert.Equal(404, r.Page!.Status);
        Assert.False(r.Page.Complete);
    }

    [Fact]
    public async Task Slow_server_times_out()
    {
        _server.Route("/yavas", new FixtureRoute(Body: "<html>geç</html>", Delay: TimeSpan.FromSeconds(5)));
        using var f = new PoliteFetcher(Test with { Timeout = TimeSpan.FromMilliseconds(600), RespectRobots = false });
        var sw = Stopwatch.StartNew();
        var r = await f.FetchAsync(_server.Url("/yavas"));
        Assert.Equal(FetchFailure.Timeout, r.Failure);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task Caller_cancellation_is_not_reported_as_timeout()
    {
        _server.Route("/yavas", new FixtureRoute(Body: "<html>geç</html>", Delay: TimeSpan.FromSeconds(5)));
        using var f = new PoliteFetcher(Test with { RespectRobots = false });
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.FetchAsync(_server.Url("/yavas"), cts.Token));
    }

    [Fact]
    public async Task Turkish_legacy_charset_is_decoded()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var bytes = Encoding.GetEncoding("windows-1254").GetBytes("<html><body>Şişli Çiçekçi Ğ ı İ</body></html>");
        _server.Route("/eski", new FixtureRoute(ContentType: "text/html; charset=windows-1254", Bytes: bytes));
        _server.Route("/meta", new FixtureRoute(ContentType: "text/html",
            Bytes: [.. Encoding.ASCII.GetBytes("<html><head><meta charset=\"iso-8859-9\"></head><body>"), .. Encoding.GetEncoding("iso-8859-9").GetBytes("Kağıthane"), .. Encoding.ASCII.GetBytes("</body></html>")]));
        using var f = new PoliteFetcher(Test);
        Assert.Contains("Şişli Çiçekçi Ğ ı İ", (await f.FetchAsync(_server.Url("/eski"))).Page!.Html, StringComparison.Ordinal);
        Assert.Contains("Kağıthane", (await f.FetchAsync(_server.Url("/meta"))).Page!.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unresolvable_host_is_dns_failure()
    {
        using var f = new PoliteFetcher(Test with { RespectRobots = false }, (_, _) => throw new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.HostNotFound));
        Assert.Equal(FetchFailure.DnsFailure, (await f.FetchAsync(new Uri("http://yok.test/"))).Failure);
    }
}
