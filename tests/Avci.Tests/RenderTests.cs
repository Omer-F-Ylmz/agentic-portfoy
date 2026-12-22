using System.Net;
using System.Net.Sockets;
using Avci.Audit;
using Avci.Core;
using Avci.Fetch;
using Avci.Render;

namespace Avci.Tests;

/// <summary>Shared Chromium for the render tests. Fails loudly when the browser is missing so CI cannot silently skip.</summary>
public sealed class ChromiumFixture : IAsyncLifetime
{
    public static readonly FetchOptions Options = new() { AllowLoopback = true, PerHostDelay = TimeSpan.Zero, Timeout = TimeSpan.FromSeconds(30) };

    public PoliteFetcher Fetcher { get; } = new(Options, Resolve);

    public PlaywrightRenderer Renderer { get; private set; } = null!;

    internal static Task<IPAddress[]> Resolve(string host, CancellationToken ct) => host switch
    {
        "intranet.test" => Task.FromResult(new[] { IPAddress.Parse("10.20.30.40") }),
        "metadata.test" => Task.FromResult(new[] { IPAddress.Parse("169.254.169.254") }),
        _ when IPAddress.TryParse(host, out var a) => Task.FromResult(new[] { a }),
        _ => throw new SocketException((int)SocketError.HostNotFound),
    };

    public async Task InitializeAsync()
    {
        var (renderer, error) = await PlaywrightRenderer.TryCreateAsync(Fetcher, new RenderOptions { Timeout = TimeSpan.FromSeconds(60), Settle = TimeSpan.FromMilliseconds(400) });
        Renderer = renderer ?? throw new InvalidOperationException("Chromium başlatılamadı (playwright.ps1 install chromium): " + error);
    }

    public async Task DisposeAsync()
    {
        if (Renderer is not null) await Renderer.DisposeAsync();
        Fetcher.Dispose();
    }
}

[Trait("Category", "Render")]
public class RenderTests(ChromiumFixture chromium) : IClassFixture<ChromiumFixture>
{
    private const string Filler = "<p>Yıllardır mahallemizde hizmet veriyoruz. Ekibimiz deneyimli ustalardan oluşur, her müşteriye özen gösterir. Kaliteli malzeme, temiz ortam ve uygun fiyat ilkemizdir. Pazartesi - Cumartesi açığız, pazar günleri kapalıyız. Bu metin sayfanın sunucuda çizildiğini göstermek için yeterince uzundur ve başka bilgi içermez.</p>";

    private static string Page(string body, string head = "") =>
        $"<!doctype html><html lang=\"tr\"><head><meta charset=\"utf-8\"><title>Örnek</title><meta name=\"viewport\" content=\"width=device-width\"><meta name=\"description\" content=\"x\">{head}</head><body><h1>Örnek</h1>{Filler}{body}</body></html>";

    private async Task<(RenderedAudit Audit, FixtureServer Server)> RunAsync(string html, string sector = "Kuaför", IPageRenderer? renderer = null, bool useRenderer = true, Action<FixtureServer>? setup = null)
    {
        var server = await FixtureServer.StartAsync();
        server.Html("/", html);
        setup?.Invoke(server);
        var fetched = await chromium.Fetcher.FetchAsync(server.Url("/"));
        Assert.True(fetched.Ok, fetched.Failure + " " + fetched.Detail);
        var auditor = new RenderingAuditor(new Auditor(), useRenderer ? renderer ?? chromium.Renderer : null);
        var result = await auditor.AuditAsync(new Business("t", "Örnek", sector), [HtmlPage.Parse(fetched.Page!)], 2026);
        return (result, server);
    }

    [Fact]
    public async Task Whatsapp_button_added_by_script_is_found_after_render()
    {
        var html = Page("<script>var a=document.createElement('a');a.href='https://wa.me/905551112233';a.textContent='Yaz';document.body.appendChild(a);</script>");
        var (audit, server) = await RunAsync(html);
        await using var _ = server;
        Assert.True(audit.Rendered);
        Assert.Equal(Presence.Present, audit.Report.Get("whatsapp")!.Presence);
    }

    [Fact]
    public async Task Without_a_renderer_script_sensitive_absence_is_unknown()
    {
        var (audit, server) = await RunAsync(Page(""), useRenderer: false);
        await using var _ = server;
        var wa = audit.Report.Get("whatsapp")!;
        Assert.Equal(Presence.Unknown, wa.Presence);
        Assert.Contains("çizilmiş sayfa alınamadı", wa.Note);
        Assert.Equal(Presence.Present, audit.Report.Get("mobile")!.Presence);
    }

    [Fact]
    public async Task Rendered_page_confirms_a_real_absence()
    {
        var (audit, server) = await RunAsync(Page("<script>document.body.appendChild(document.createElement('div'));</script>"));
        await using var _ = server;
        Assert.True(audit.Rendered);
        Assert.Equal(Presence.Absent, audit.Report.Get("whatsapp")!.Presence);
        Assert.Equal(Presence.Absent, audit.Report.Get("social")!.Presence);
    }

    [Fact]
    public async Task Spa_shell_is_audited_on_the_drawn_dom()
    {
        var html = "<!doctype html><html lang=\"tr\"><head><meta charset=\"utf-8\"><title>Örnek</title><meta name=\"viewport\" content=\"width=device-width\"></head><body><div id=\"root\"></div>" +
                   "<script>document.getElementById('root').innerHTML='<h1>Kuaför</h1>" + Filler.Replace("'", "\\'") + "<a href=\"https://instagram.com/ornekkuafor\">Instagram</a><a href=\"/randevu\">Online Randevu Al</a>';</script></body></html>";
        var (audit, server) = await RunAsync(html);
        await using var _ = server;
        Assert.True(audit.Rendered);
        Assert.Equal(Presence.Present, audit.Report.Get("social")!.Presence);
        Assert.Equal(Presence.Present, audit.Report.Get("booking")!.Presence);
        Assert.Equal(Presence.Absent, audit.Report.Get("whatsapp")!.Presence);
    }

    [Fact]
    public async Task Spa_whose_bundle_fails_stays_unknown_after_render()
    {
        var html = "<!doctype html><html lang=\"tr\"><head><meta charset=\"utf-8\"><title>Örnek</title></head><body><div id=\"root\"></div><script src=\"/yok.js\"></script></body></html>";
        var (audit, server) = await RunAsync(html);
        await using var _ = server;
        Assert.False(audit.Rendered && audit.RenderFailure is null);
        Assert.Equal(Presence.Unknown, audit.Report.Get("whatsapp")!.Presence);
        Assert.Equal(Presence.Unknown, audit.Report.Get("social")!.Presence);
    }

    [Fact]
    public async Task Beacon_request_counts_as_analytics()
    {
        var (audit, server) = await RunAsync(Page("<script src=\"/t.js\"></script>"), setup: s => s.Route("/t.js",
            new FixtureRoute(ContentType: "application/javascript", Body: "var i=new Image();i.src='https://www.google-analytics.com/g/collect?v=2&tid=G-TEST';")));
        await using var _ = server;
        var f = audit.Report.Get("analytics")!;
        Assert.Equal(Presence.Present, f.Presence);
        Assert.Contains("çizilmiş sayfa isteği", f.Evidence[0].Detail);
    }

    [Fact]
    public async Task Browser_never_reaches_other_hosts_on_its_own()
    {
        await using var target = await FixtureServer.StartAsync();
        target.Html("/sir", "gizli");
        var t = target.BaseUrl.ToString().TrimEnd('/');
        var html = Page($$"""
            <img src="{{t}}/sir?img">
            <script>
              navigator.sendBeacon('{{t}}/sir?beacon', 'x');
              try { new WebSocket('{{t.Replace("http", "ws")}}/sir?ws'); } catch (e) {}
              fetch('http://intranet.test/sir').catch(function(){});
              fetch('http://metadata.test/latest/meta-data/').catch(function(){});
              fetch('http://10.0.0.1/').catch(function(){});
              var s=document.createElement('script'); s.src='http://169.254.169.254/x.js'; document.head.appendChild(s);
              fetch('{{t}}/sir?post', {method:'POST', body:'x'}).catch(function(){});
            </script>
            """);
        var (audit, server) = await RunAsync(html);
        await using var _ = server;
        Assert.True(audit.Rendered);
        Assert.DoesNotContain(target.Hits, h => h.Path.StartsWith("/sir", StringComparison.Ordinal));
        Assert.True(audit.Render!.Aborted >= 5, "aborted " + audit.Render.Aborted);
        Assert.Contains(audit.Render.Requests, r => r.Host == "intranet.test");
    }

    [Fact]
    public async Task Request_budget_turns_absence_into_unknown()
    {
        var scripts = string.Concat(Enumerable.Range(0, 40).Select(i => $"<script src=\"/s{i}.js\"></script>"));
        var server = await FixtureServer.StartAsync();
        await using var _ = server;
        server.Html("/", Page(scripts));
        for (var i = 0; i < 40; i++) server.Route($"/s{i}.js", new FixtureRoute(ContentType: "application/javascript", Body: "var x" + i + "=1;"));
        await using var small = (await PlaywrightRenderer.TryCreateAsync(chromium.Fetcher, new RenderOptions { MaxRequests = 5, Settle = TimeSpan.FromMilliseconds(200) })).Renderer!;
        var fetched = await chromium.Fetcher.FetchAsync(server.Url("/"));
        var audit = await new RenderingAuditor(new Auditor(), small).AuditAsync(new Business("t", "Örnek", "Kuaför"), [HtmlPage.Parse(fetched.Page!)], 2026);
        Assert.True(audit.Render!.BudgetExhausted);
        Assert.Equal(Presence.Unknown, audit.Report.Get("whatsapp")!.Presence);
    }

    [Fact]
    public async Task Static_present_is_kept_and_no_render_when_nothing_is_missing()
    {
        var html = Page("<a href=\"https://wa.me/905551112233\">w</a><a href=\"https://instagram.com/ornek\">i</a><a href=\"/randevu\">Online Randevu Al</a><p>Tel: 0212 555 11 22</p>" +
                        "<script async src=\"https://www.googletagmanager.com/gtag/js?id=G-ABC123\"></script>");
        var (audit, server) = await RunAsync(html);
        await using var _ = server;
        Assert.Null(audit.Render);
        Assert.Equal(Presence.Present, audit.Report.Get("whatsapp")!.Presence);
    }

    [Fact]
    public async Task Static_evidence_survives_a_script_that_hides_it()
    {
        var (audit, server) = await RunAsync(Page("<a id=\"w\" href=\"https://wa.me/905551112233\">w</a><script>document.getElementById('w').remove();</script>"));
        await using var _ = server;
        Assert.True(audit.Rendered);
        Assert.Equal(Presence.Present, audit.Report.Get("whatsapp")!.Presence);
    }

    [Fact]
    public async Task Page_that_never_stops_running_cannot_hang_the_batch()
    {
        await using var quick = (await PlaywrightRenderer.TryCreateAsync(chromium.Fetcher, new RenderOptions { Timeout = TimeSpan.FromSeconds(4), Settle = TimeSpan.FromMilliseconds(200) })).Renderer!;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var (audit, server) = await RunAsync(Page("<script>addEventListener('load',function(){setTimeout(function(){for(;;){}},10)});</script>"), renderer: quick);
        await using var _ = server;
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(40), sw.Elapsed.ToString());
        Assert.False(audit.Rendered && audit.RenderFailure is null);
        Assert.Equal(Presence.Unknown, audit.Report.Get("whatsapp")!.Presence);
    }

    [Fact]
    public async Task Script_cut_short_on_the_way_never_becomes_a_missing_feature()
    {
        var (audit, server) = await RunAsync(Page("<script src=\"/w.js\"></script>"), setup: s => s.Route("/w.js", new FixtureRoute(ContentType: "application/javascript", Body: "var a=1;", CutShort: true)));
        await using var _ = server;
        Assert.True(audit.Render!.BudgetExhausted);
        Assert.Equal(Presence.Unknown, audit.Report.Get("whatsapp")!.Presence);
        Assert.Equal(Presence.Unknown, audit.Report.Get("social")!.Presence);
    }

    [Fact]
    public async Task Script_that_moves_the_visitor_to_another_domain_blocks_every_claim()
    {
        var target = new FakeRenderer(new Uri("https://baska-firma.example/"), Page(""));
        var (audit, server) = await RunAsync(Page("").Replace("<meta name=\"viewport\" content=\"width=device-width\">", ""), renderer: target);
        await using var _ = server;
        Assert.NotNull(audit.Report.Blocker);
        Assert.DoesNotContain(audit.Report.Findings, f => f.Presence == Presence.Absent && f.Detector != Auditor.MaintenanceId);
        Assert.Equal(Presence.Unknown, audit.Report.Get("mobile")!.Presence);
    }

    private sealed class FakeRenderer(Uri final, string html) : IPageRenderer
    {
        public Task<RenderResult> RenderAsync(Uri url, CancellationToken ct = default) => Task.FromResult(new RenderResult(final, html, [], 0, false, null));
    }

    [Fact]
    public async Task Robots_disallow_stops_rendering()
    {
        var server = await FixtureServer.StartAsync();
        await using var _ = server;
        server.Html("/", Page(""));
        server.Route("/robots.txt", new FixtureRoute(ContentType: "text/plain", Body: "User-agent: *\nAllow: /$\nDisallow: /gizli"));
        var r = await chromium.Renderer.RenderAsync(server.Url("/gizli"));
        Assert.False(r.Ok);
        Assert.Contains("robots", r.Failure);
    }
}
