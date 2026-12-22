using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Avci.Audit;
using Avci.Core;
using Avci.Fetch;
using Avci.Render;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
Console.OutputEncoding = Encoding.UTF8;
var repo = FindRoot();
// --sites <folder> reads other sites in the same format, for example those of the crowd test; nothing is written then.
var other = Array.IndexOf(args, "--sites") is >= 0 and var at && at + 1 < args.Length ? args[at + 1] : null;
var root = other ?? Path.Combine(repo, "bench", "avci-sites");
var truth = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "truth.json"))).RootElement;
var year = truth.GetProperty("year").GetInt32();
var sites = truth.GetProperty("sites").EnumerateArray().ToList();
var withRender = args.Contains("--render");
if (args.Contains("--drafts")) return await DraftEval.RunAsync(repo, sites, year, (s) => Load(s));
if (args.Contains("--perf"))
{
    var raw = sites.Select(s => (Site: s, Html: File.ReadAllText(Path.Combine(root, s.GetProperty("id").GetString()!, "index.html")))).ToList();
    if (args.Contains("--heavy"))
    {
        var block = "<div class=\"urun\"><a href=\"/urun/{0}\"><img src=\"/img/{0}.jpg\" alt=\"Ürün {0}\"></a><h3>Ürün adı {0}</h3><p>Açıklama metni, malzeme ve ölçü bilgisi, kargo ve iade koşulları burada yazıyor.</p><button data-id=\"{0}\">Sepete Ekle</button></div>";
        var heavy = "<!doctype html><html lang=\"tr\"><head><title>Ağır</title><script>" + new string('x', 80_000) + "</script></head><body>" + string.Concat(Enumerable.Range(0, 800).Select(i => string.Format(CultureInfo.InvariantCulture, block, i))) + "</body></html>";
        raw = [.. raw.Select(r => (r.Site, heavy))];
    }
    var perfAuditor = new Auditor();
    for (var w = 0; w < 3; w++)
        foreach (var (s, h) in raw) perfAuditor.Audit(new Business("w", "w", s.GetProperty("sector").GetString()!), [Page(new Uri(s.GetProperty("url").GetString()!), h, 200, false)], year);
    const int rounds = 30;
    var before = GC.GetTotalAllocatedBytes(true);
    var parseSw = new Stopwatch();
    var auditSw = new Stopwatch();
    for (var r = 0; r < rounds; r++)
        foreach (var (s, h) in raw)
        {
            parseSw.Start();
            var p = Page(new Uri(s.GetProperty("url").GetString()!), h, 200, false);
            parseSw.Stop();
            auditSw.Start();
            perfAuditor.Audit(new Business("p", "p", s.GetProperty("sector").GetString()!), [p], year);
            auditSw.Stop();
        }
    var n = rounds * raw.Count;
    var kb = raw.Average(x => Encoding.UTF8.GetByteCount(x.Html)) / 1024;
    var report = string.Create(CultureInfo.InvariantCulture,
        $"# AVCI.NET CPU ölçümü{(args.Contains("--heavy") ? " (ağır sayfa)" : "")}\n\n{raw.Count} bench sayfası × {rounds} tur (ortalama {kb:0.0} KB). Sayfa başına ayrıştırma {parseSw.Elapsed.TotalMilliseconds / n:0.00} ms, 14 dedektör {auditSw.Elapsed.TotalMilliseconds / n:0.00} ms, ayrılan bellek {(GC.GetTotalAllocatedBytes(true) - before) / n / 1024.0:0} KB/sayfa.\n");
    Console.WriteLine(report);
    File.AppendAllText(Path.Combine(repo, "evals", "avci-perf.md"), report + "\n");
    return 0;
}

var auditor = new Auditor();
var modes = new List<(string Name, string Key, List<Cell> Cells, TimeSpan Elapsed)>();

var sw = Stopwatch.StartNew();
var cells = new List<Cell>();
foreach (var site in sites)
{
    var (business, pages) = Load(site);
    Collect(cells, site, "expected", auditor.Audit(business, pages, year));
}
modes.Add(("Statik Auditor (ham katman, teklife gitmez)", "expected", cells, sw.Elapsed));

sw.Restart();
cells = [];
var noRender = new RenderingAuditor(auditor, null);
foreach (var site in sites)
{
    var (business, pages) = Load(site);
    Collect(cells, site, "expected_norender", (await noRender.AuditAsync(business, pages, year)).Report);
}
modes.Add(("Teklif hattı, tarayıcı yok", "expected_norender", cells, sw.Elapsed));

var exit = 0;
if (withRender)
{
    await using var server = await SiteServer.StartAsync(root);
    var options = new FetchOptions { AllowLoopback = true, PerHostDelay = TimeSpan.Zero, AllowedPorts = new HashSet<int> { 80, 443, server.Port }, Timeout = TimeSpan.FromSeconds(10) };
    using var fetcher = new PoliteFetcher(options, OfflineResolve);
    var (renderer, error) = await PlaywrightRenderer.TryCreateAsync(fetcher, new RenderOptions { Settle = TimeSpan.FromMilliseconds(500) });
    if (renderer is null)
    {
        Console.Error.WriteLine("Chromium başlatılamadı: " + error);
        return 2;
    }
    await using (renderer)
    {
        var rendering = new RenderingAuditor(auditor, new LocalRenderer(renderer, server.Port));
        sw.Restart();
        cells = [];
        foreach (var site in sites)
        {
            var (business, pages) = Load(site);
            Collect(cells, site, "expected_render", (await rendering.AuditAsync(business, pages, year)).Report);
        }
        modes.Add(("Teklif hattı, Chromium ile çizilmiş", "expected_render", cells, sw.Elapsed));
    }
}

var sb = new StringBuilder();
sb.AppendLine("# AVCI.NET dedektör bench'i").AppendLine();
sb.AppendLine(CultureInfo.InvariantCulture, $"{sites.Count} sentetik site (`bench/avci-sites`, üretici `tools/avci_fixtures.py`), {Detectors.All.Count} dedektör, site başına {Detectors.All.Count} hücre. {sites.Count(s => s.GetProperty("js_only").GetArrayLength() > 0 || s.GetProperty("assets").GetArrayLength() > 0)} site özelliklerini yalnız JavaScript ile ekliyor (s41–s48).").AppendLine();
sb.AppendLine("\"Gerçeğe göre yanlış yokluk\": sitede gerçekte (çizilmiş sayfada) olan ya da kanıtla karar verilemeyen bir şeye \"yok\" demek. Teklif hattında bu sayı 0 olmak zorunda; ham statik katmanda JavaScript ile eklenen özellikler yüzünden 0 değil, bu yüzden teklif hattı onu tek başına kullanmıyor.").AppendLine();
sb.AppendLine("| Mod | Gerçeğe göre yanlış yokluk | Doğruluk (kendi beklentisine göre) | Yokluk recall (gerçeğe göre) | Süre |");
sb.AppendLine("|---|---|---|---|---|");
foreach (var m in modes)
{
    var scored = m.Cells.Where(c => c.Truth != "n/a").ToList();
    var falseAbsent = m.Cells.Count(c => c.Actual == "Absent" && c.Truth != "Absent");
    var wrong = m.Cells.Count(c => c.Expected != c.Actual);
    var realAbsent = scored.Count(c => c.Truth == "Absent");
    var caught = scored.Count(c => c.Truth == "Absent" && c.Actual == "Absent");
    sb.AppendLine(CultureInfo.InvariantCulture, $"| {m.Name} | **{falseAbsent}** | {1.0 - (double)wrong / m.Cells.Count:P1} ({m.Cells.Count - wrong}/{m.Cells.Count}) | {(double)caught / Math.Max(1, realAbsent):P1} ({caught}/{realAbsent}) | {m.Elapsed.TotalMilliseconds:0} ms |");
    if (m.Key != "expected" && (falseAbsent > 0 || wrong > m.Cells.Count * 0.02)) exit = 1;
}
if (!withRender) sb.AppendLine().AppendLine("Çizilmiş mod için: `dotnet run --project evals/Avci.Bench -- --render` (Chromium gerekir).");
foreach (var m in modes)
{
    var wrong = m.Cells.Where(c => c.Expected != c.Actual).ToList();
    if (wrong.Count == 0) continue;
    sb.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"{m.Name}, beklentiden sapan hücreler:").AppendLine();
    foreach (var w in wrong) sb.AppendLine(CultureInfo.InvariantCulture, $"- {w.Site} `{w.Detector}`: beklenen {w.Expected}, çıkan {w.Actual} ({w.Note})");
}
Console.WriteLine(sb.ToString());
if (withRender && other is null) File.WriteAllText(Path.Combine(repo, "evals", "avci-audit-bench.md"), sb.ToString());
return exit;

void Collect(List<Cell> into, JsonElement site, string key, AuditReport report)
{
    var real = site.GetProperty("expected_render");
    foreach (var exp in site.GetProperty(key).EnumerateObject())
    {
        var f = report.Get(exp.Name);
        into.Add(new Cell(site.GetProperty("id").GetString()!, exp.Name, exp.Value.GetString()!, real.GetProperty(exp.Name).GetString()!, f?.Presence.ToString() ?? "n/a", f?.Note));
    }
}

(Business, List<HtmlPage>) Load(JsonElement site)
{
    var id = site.GetProperty("id").GetString()!;
    var url = new Uri(site.GetProperty("url").GetString()!);
    var pages = new List<HtmlPage> { Page(url, File.ReadAllText(Path.Combine(root, id, "index.html")), site.GetProperty("status").GetInt32(), site.GetProperty("truncated").GetBoolean()) };
    foreach (var name in site.GetProperty("pages").EnumerateArray().Select(p => p.GetString()!).Where(p => p != "index.html"))
        pages.Add(Page(new Uri(url, name.Replace(".html", "", StringComparison.Ordinal)), File.ReadAllText(Path.Combine(root, id, name)), 200, false));
    return (new Business(id, id, site.GetProperty("sector").GetString()!, Website: url.ToString()), pages);
}

static HtmlPage Page(Uri url, string html, int status, bool truncated) =>
    HtmlPage.Parse(new PageSnapshot(url, url, status, "text/html", new Dictionary<string, string>(), html, [], TimeSpan.FromMilliseconds(120), Encoding.UTF8.GetByteCount(html), truncated));

static Task<IPAddress[]> OfflineResolve(string host, CancellationToken ct) =>
    System.Text.RegularExpressions.Regex.IsMatch(host, @"^s\d{2,3}\.ornek\.test$")
        ? Task.FromResult(new[] { IPAddress.Loopback })
        : throw new SocketException((int)SocketError.HostNotFound);

static string FindRoot()
{
    for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        if (File.Exists(Path.Combine(d.FullName, "AgentKit.slnx"))) return d.FullName;
    throw new InvalidOperationException("Depo kökü bulunamadı");
}

/// <summary>
/// Draft eval: one e-mail and one WhatsApp draft per bench site through the free model chain (keys only from the local
/// environment), each re-checked by the rules. Without keys every draft comes from the template, which the report says.
/// </summary>
internal static class DraftEval
{
    private static readonly Avci.Agent.SenderProfile Sender = new("Deniz Örnekçi", "web tasarımcısı", "deniz@tasarim.example", "0555 000 00 00",
        "https://tasarim.example/isler", "https://tasarim.example/paketler");

    public static async Task<int> RunAsync(string repo, List<JsonElement> sites, int year, Func<JsonElement, (Business, List<HtmlPage>)> load)
    {
        var providers = Omer.AgentKit.Providers.DefaultChain().Where(p => p.IsConfigured).ToList();
        Microsoft.Extensions.AI.IChatClient? chat = providers.Count > 0 ? new Omer.AgentKit.LlmRouter(providers) : null;
        var agent = new Avci.Agent.OfferAgent(chat, Sender);
        var rows = new List<(string Site, Avci.Agent.Channel Channel, Avci.Agent.DraftOutcome Outcome, IReadOnlyList<string> Violations, long Ms)>();
        foreach (var site in sites)
        {
            var (business, pages) = load(site);
            var audit = new RenderedAudit(new Auditor().Audit(business, pages, year, rendered: true), null, null);
            foreach (var channel in new[] { Avci.Agent.Channel.Email, Avci.Agent.Channel.WhatsApp })
            {
                var sw = Stopwatch.StartNew();
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                Avci.Agent.DraftOutcome o;
                try
                {
                    o = await agent.ProposeAsync(business, audit, channel, cts.Token);
                }
                catch (OperationCanceledException)
                {
                    o = await new Avci.Agent.OfferAgent(null, Sender).ProposeAsync(business, audit, channel);
                    o = o with { RejectedAttempts = ["model 90 sn içinde cevap vermedi"] };
                }
                var v = o.Draft is null ? [] : Avci.Agent.DraftRules.Check(o.Draft, new Avci.Agent.DraftContext(business, audit.Report, Sender, []));
                rows.Add((business.Id, channel, o, v, sw.ElapsedMilliseconds));
                Console.Error.WriteLine($"{business.Id} {channel}: {o.Draft?.Source ?? o.Skipped} red={o.RejectedAttempts.Count} ihlal={v.Count} {sw.ElapsedMilliseconds} ms");
            }
        }
        var drafts = rows.Where(r => r.Outcome.Draft is not null).ToList();
        var llm = drafts.Count(r => r.Outcome.Draft!.Source == "llm");
        var clean = drafts.Count(r => r.Violations.Count == 0);
        var unbound = drafts.Sum(r => r.Violations.Count(x => x.Contains("bağsız", StringComparison.Ordinal)));
        var sb = new StringBuilder();
        sb.AppendLine("# AVCI.NET taslak değerlendirmesi").AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"{sites.Count} bench sitesi × 2 kanal. Model zinciri: {(providers.Count == 0 ? "yok (anahtar yok, hepsi şablon)" : string.Join(" → ", providers.Select(p => p.Name)))}. Bulgular statik denetimden, çizilmiş sayılarak (taslak katmanını sınamak için).").AppendLine();
        sb.AppendLine("| Ölçüt | Sonuç | Hedef |");
        sb.AppendLine("|---|---|---|");
        sb.AppendLine(CultureInfo.InvariantCulture, $"| Taslak kural uyumu | **{(double)clean / Math.Max(1, drafts.Count):P1}** ({clean}/{drafts.Count}) | %100 |");
        sb.AppendLine(CultureInfo.InvariantCulture, $"| Bağsız iddia | **{unbound}** | 0 |");
        sb.AppendLine(CultureInfo.InvariantCulture, $"| Modelin yazdığı (ilk ya da düzeltilmiş) | {llm} | — |");
        sb.AppendLine(CultureInfo.InvariantCulture, $"| Şablona düşen | {drafts.Count - llm} | — |");
        sb.AppendLine(CultureInfo.InvariantCulture, $"| Reddedilip geri gönderilen model yanıtı | {rows.Sum(r => r.Outcome.RejectedAttempts.Count)} | — |");
        sb.AppendLine(CultureInfo.InvariantCulture, $"| Taslak yazılmayan (bakım, kanıtlı eksik yok) | {rows.Count - drafts.Count} | — |");
        sb.AppendLine(CultureInfo.InvariantCulture, $"| p95 süre | {Percentile(rows.Select(r => r.Ms).ToList(), 0.95)} ms | — |").AppendLine();
        var reasons = rows.SelectMany(r => r.Outcome.RejectedAttempts).SelectMany(a => a.Split("; ")).Select(x => System.Text.RegularExpressions.Regex.Replace(x, @"^deneme \d+: ", "")).Select(x => x.Split(':')[0]).GroupBy(x => x).OrderByDescending(g => g.Count()).Take(10).ToList();
        if (reasons.Count > 0)
        {
            sb.AppendLine("Filtrenin en sık reddettiği şeyler:").AppendLine();
            foreach (var g in reasons) sb.AppendLine(CultureInfo.InvariantCulture, $"- {g.Key}: {g.Count()}");
            sb.AppendLine();
        }
        var sample = drafts.FirstOrDefault(r => r.Outcome.Draft!.Source == "llm" && r.Channel == Avci.Agent.Channel.Email);
        if (sample.Outcome is not null)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Örnek model taslağı ({sample.Site}, {sample.Outcome.Draft!.Provider}):").AppendLine();
            sb.AppendLine("```").AppendLine("Konu: " + sample.Outcome.Draft.Subject).AppendLine().AppendLine(sample.Outcome.Draft.Body).AppendLine("```");
        }
        Console.WriteLine(sb.ToString());
        // The folder is the repository this tool runs in.
        // nosemgrep: csharp.lang.security.filesystem.unsafe-path-combine.unsafe-path-combine
        File.WriteAllText(Path.Combine(repo, "evals", "avci-draft-eval.md"), sb.ToString());
        return clean == drafts.Count && unbound == 0 ? 0 : 1;
    }

    private static long Percentile(List<long> xs, double p)
    {
        if (xs.Count == 0) return 0;
        xs.Sort();
        return xs[Math.Min(xs.Count - 1, (int)Math.Ceiling(p * xs.Count) - 1)];
    }
}

internal sealed record Cell(string Site, string Detector, string Expected, string Truth, string Actual, string? Note);

/// <summary>Serves bench/avci-sites by Host header: sNN.ornek.test:port/ is the folder sNN. Only bench files, nothing else.</summary>
internal sealed class SiteServer : IAsyncDisposable
{
    private readonly WebApplication _app;

    private SiteServer(WebApplication app) => _app = app;

    public int Port { get; private set; }

    public static async Task<SiteServer> StartAsync(string root)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        var full = Path.GetFullPath(root);
        app.Run(async ctx =>
        {
            var host = ctx.Request.Host.Host;
            var id = host.EndsWith(".ornek.test", StringComparison.OrdinalIgnoreCase) ? host[..host.IndexOf('.', StringComparison.Ordinal)] : "";
            var rel = ctx.Request.Path.Value?.TrimStart('/') ?? "";
            if (rel.Length == 0) rel = "index.html";
            var path = Path.GetFullPath(Path.Combine(full, id, rel));
            if (id.Length == 0 || !path.StartsWith(Path.Combine(full, id) + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !File.Exists(path))
            {
                ctx.Response.StatusCode = 404;
                return;
            }
            ctx.Response.ContentType = path.EndsWith(".js", StringComparison.Ordinal) ? "application/javascript; charset=utf-8" : "text/html; charset=utf-8";
            await ctx.Response.SendFileAsync(path);
        });
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new SiteServer(app) { Port = new Uri(address).Port };
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

/// <summary>Points https://sNN.ornek.test/ at the local server's port; everything else goes through the real renderer unchanged.</summary>
internal sealed class LocalRenderer(PlaywrightRenderer inner, int port) : IPageRenderer
{
    public async Task<RenderResult> RenderAsync(Uri url, CancellationToken ct = default)
    {
        var local = new UriBuilder(url) { Scheme = Uri.UriSchemeHttp, Port = port }.Uri;
        var r = await inner.RenderAsync(local, ct);
        return r with { Url = url };
    }
}
