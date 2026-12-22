using System.Diagnostics;
using System.Text;
using Avci.Audit;
using Avci.Cli;
using Avci.Core;
using Avci.Fetch;
using Avci.Render;

namespace Avci.Tests;

/// <summary>Pages and servers that try to slow down, break or mislead the audit.</summary>
public class HostilePageTests
{
    private static string Times(string s, int n) => new StringBuilder(s.Length * n).Insert(0, s, n).ToString();

    public static TheoryData<string, string> Pages() => new()
    {
        { "gizli e-posta deseni", "<p>" + Times("a.b-c ", 20_000) + "</p><p>" + Times("a[at]", 20_000) + "</p>" },
        { "at işareti dizisi", "<p>" + Times("a@b-", 30_000) + "</p>" },
        { "tek uzun kelime", "<p>" + new string('a', 190_000) + "</p>" },
        { "iç içe düğmeler", Times("<div role=\"button\">", 20_000) + "x" + Times("</div>", 20_000) },
        { "iç içe etiketler", Times("<div onclick=x title=y aria-label=z>a", 60_000) },
        { "iç içe başlıklar", Times("<div><h1>a", 30_000) },
        { "facebook dizisi", "<div data-x=\"" + Times("connect.facebook.net/", 90_000) + "\"></div>" },
        { "elfsight dizisi", "<div data-x=\"" + Times("elfsight", 200_000) + "\"></div>" },
        { "derin iç içe", Times("<div>", 100_000) + "x" },
        { "telif dizisi", "<p>" + Times("© 2019   ", 20_000) + "</p>" },
        { "çok form", Times("<form><input name=a><button>randevu</button></form>", 10_000) },
        { "rakam dizisi", "<p>" + Times("0 5", 40_000) + "</p>" },
    };

    [Theory]
    [MemberData(nameof(Pages))]
    public void Audit_time_stays_bounded(string name, string body)
    {
        var html = "<!doctype html><html lang=\"tr\"><head><title>x</title></head><body>" + body + "</body></html>";
        var sw = Stopwatch.StartNew();
        var report = new Auditor().Audit(new Business("t", "Örnek", "Kuaför"), [Fixtures.Page(new Uri("https://ornek.test/"), html)], 2026);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20), $"{name}: {sw.Elapsed}");
        Assert.NotEmpty(report.Findings);
    }

    [Fact]
    public void Visible_text_keeps_document_order_and_skips_hidden_parts()
    {
        var page = Fixtures.Page(new Uri("https://ornek.test/"), "<body>bir<div><b>iki</b> üç<script>x</script><svg><text>y</text></svg></div><style>z</style><p>dört</p></body>");
        Assert.Equal("bir iki üç dört", page.VisibleText);
    }

    [Fact]
    public void Too_many_links_leave_link_questions_open()
    {
        var links = string.Concat(Enumerable.Range(0, 5200).Select(i => $"<a href=\"/u/{i}\">x</a>")) + "<a href=\"https://instagram.com/ornek\"></a>";
        var report = new Auditor().Audit(new Business("t", "Örnek", "Kuaför"), [Fixtures.Page(new Uri("https://ornek.test/"), $"<html><body>{links}</body></html>")], 2026);
        Assert.NotEqual(Presence.Absent, report.Get("social")!.Presence);
        Assert.Equal(Presence.Absent, report.Get("local-schema")!.Presence);
    }

    [Theory]
    [InlineData("MobilePhoneStore")]
    [InlineData("AutoBodyShop")]
    [InlineData("GeneralContractor")]
    [InlineData("schema:LocalBusiness")]
    [InlineData("https://schema.org/DryCleaningOrLaundry")]
    public void Less_common_business_types_count_as_local_schema(string type)
    {
        var html = $"<html><body><script type=\"application/ld+json\">{{\"@type\":\"{type}\"}}</script></body></html>";
        Assert.Equal(Presence.Present, new Auditor().Audit(new Business("t", "Örnek", "Kuaför"), [Fixtures.Page(new Uri("https://ornek.test/"), html)], 2026).Get("local-schema")!.Presence);
    }

    [Theory]
    [InlineData("<p>Bizi arayın: 532 123 45 67</p>", Presence.Present)]
    [InlineData("<p>Mahallenin berberi. Sipariş no 95321234567</p>", Presence.Absent)]
    public void Mobile_number_without_a_leading_zero_is_a_phone(string body, Presence expected) =>
        Assert.Equal(expected, new Auditor().Audit(new Business("t", "Örnek", "Kuaför"), [Fixtures.Page(new Uri("https://ornek.test/"), "<html><body>" + body + "</body></html>")], 2026, rendered: true).Get("contact")!.Presence);

    [Fact]
    public void Slow_pattern_costs_one_answer_not_the_audit()
    {
        var report = new Auditor([new Slow()]).Audit(new Business("t", "Örnek", "Kuaför"), [Fixtures.Page(new Uri("https://ornek.test/"), "<body>x</body>")], 2026);
        Assert.Equal(Presence.Unknown, report.Get("yavas")!.Presence);
    }

    private sealed class Slow : IDetector
    {
        public string Id => "yavas";
        public bool ScriptSensitive => false;
        public bool AppliesTo(SectorKind sector) => true;
        public Finding Detect(AuditInput input) => throw new System.Text.RegularExpressions.RegexMatchTimeoutException();
    }
}

public sealed class HostileServerTests : IAsyncLifetime
{
    private FixtureServer _server = null!;

    public async Task InitializeAsync() => _server = await FixtureServer.StartAsync();

    public async Task DisposeAsync() => await _server.DisposeAsync();

    private static PoliteFetcher Fetcher() => new(new FetchOptions { AllowLoopback = true, PerHostDelay = TimeSpan.Zero, Timeout = TimeSpan.FromSeconds(20) });

    [Fact]
    public async Task Corrupt_compression_and_cut_bodies_are_failures_not_crashes()
    {
        _server.Route("/gzip", new FixtureRoute(Bytes: [0x1f, 0x8b, 8, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9], Headers: new Dictionary<string, string> { ["Content-Encoding"] = "gzip" }));
        _server.Route("/kesik", new FixtureRoute(Body: "<html><body>yarım", CutShort: true));
        using var f = Fetcher();
        foreach (var path in new[] { "/gzip", "/kesik" })
        {
            Assert.False((await f.FetchAsync(_server.Url(path))).Ok, path);
            Assert.False((await f.FetchResourceAsync(_server.Url(path))).Ok, path);
        }
        Assert.Equal(FetchFailure.BrokenResponse, (await f.FetchAsync(_server.Url("/gzip"))).Failure);
    }

    [Fact]
    public async Task Robots_that_never_answers_means_no()
    {
        _server.Route("/robots.txt", new FixtureRoute(ContentType: "text/plain", Body: "User-agent: *\nDisallow: /", Delay: TimeSpan.FromSeconds(30)));
        _server.Html("/", "<html><body>x</body></html>");
        using var f = new PoliteFetcher(new FetchOptions { AllowLoopback = true, PerHostDelay = TimeSpan.Zero, Timeout = TimeSpan.FromSeconds(1) });
        Assert.False((await f.FetchAsync(_server.Url("/"))).Ok);
        Assert.Equal(FetchFailure.RobotsDisallowed, (await f.FetchAsync(_server.Url("/"))).Failure);
        Assert.Equal(0, _server.HitCount("/"));
    }
}

public sealed class BatchResilienceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("avci-dayanak-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task One_business_that_fails_unexpectedly_does_not_stop_the_others()
    {
        await using var server = await FixtureServer.StartAsync();
        server.Html("/", "<html><body><h1>Kafe</h1><p>Kadıköy çarşısında her gün taze çekilmiş kahve.</p></body></html>");
        var input = Path.Combine(_dir, "in.jsonl");
        await File.WriteAllLinesAsync(input, ["{\"id\":\"x\",\"name\":\"Bozuk\",\"sector\":\"Kafe\",\"website\":\"" + server.Url("/") + "\"}", "{\"id\":\"y\",\"name\":\"Sitesiz\",\"sector\":\"Kafe\"}"]);
        using var fetcher = new PoliteFetcher(new FetchOptions { AllowLoopback = true, PerHostDelay = TimeSpan.Zero });
        var log = new StringWriter();
        var summary = await new BatchRunner(new BatchOptions { InputPath = input, OutputDir = Path.Combine(_dir, "out"), CurrentYear = 2026 }, fetcher, new Exploding(), null, log).RunAsync();
        var results = await File.ReadAllLinesAsync(Path.Combine(_dir, "out", BatchRunner.ResultsFile));
        Assert.Equal(2, results.Length);
        Assert.Equal(1, summary.Failed);
        Assert.Contains(results, r => r.Contains("\"hata\"", StringComparison.Ordinal));
        Assert.DoesNotContain('\u001B', log.ToString());
    }

    private sealed class Exploding : IPageRenderer
    {
        public Task<RenderResult> RenderAsync(Uri url, CancellationToken ct = default) => throw new InvalidOperationException("beklenmedik\u001B[2J");
    }

    [Fact]
    public async Task Listing_without_a_scheme_falls_back_to_http_only_when_https_cannot_connect()
    {
        await using var server = await FixtureServer.StartAsync();
        server.Html("/", "<html><body>x</body></html>");
        using var fetcher = new PoliteFetcher(new FetchOptions { AllowLoopback = true, PerHostDelay = TimeSpan.Zero, Timeout = TimeSpan.FromSeconds(30) });
        var runner = new BatchRunner(new BatchOptions { InputPath = "x", OutputDir = _dir }, fetcher, null, null, TextWriter.Null);
        var r = await runner.FetchHomeAsync($"127.0.0.1:{server.BaseUrl.Port}", default);
        Assert.True(r.Ok, r.Failure + " " + r.Detail);
        Assert.Equal("http", r.Page!.FinalUrl.Scheme);
    }
}
