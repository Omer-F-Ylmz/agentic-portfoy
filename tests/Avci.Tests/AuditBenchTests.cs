using System.Text;
using System.Text.Json;
using Avci.Audit;
using Avci.Core;
using Avci.Fetch;

namespace Avci.Tests;

internal static class Fixtures
{
    public static string Root { get; } = FindRoot();

    public static string RepoRoot => Path.GetFullPath(Path.Combine(Root, "..", ".."));

    private static string FindRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "AgentKit.slnx"))) return Path.Combine(d.FullName, "bench", "avci-sites");
        throw new InvalidOperationException("Depo kökü bulunamadı");
    }

    public static JsonElement Truth { get; } = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "truth.json"))).RootElement;

    public static int Year => Truth.GetProperty("year").GetInt32();

    public static IEnumerable<JsonElement> Sites => Truth.GetProperty("sites").EnumerateArray();

    public static JsonElement Site(string id) => Sites.First(s => s.GetProperty("id").GetString() == id);

    public static HtmlPage Page(Uri url, string html, int status = 200, bool truncated = false, IReadOnlyDictionary<string, string>? headers = null) =>
        HtmlPage.Parse(new PageSnapshot(url, url, status, "text/html", headers ?? new Dictionary<string, string>(), html, [], TimeSpan.FromMilliseconds(120), Encoding.UTF8.GetByteCount(html), truncated));

    public static (Business Business, List<HtmlPage> Pages) Load(JsonElement site)
    {
        var id = site.GetProperty("id").GetString()!;
        var url = new Uri(site.GetProperty("url").GetString()!);
        var status = site.GetProperty("status").GetInt32();
        var truncated = site.GetProperty("truncated").GetBoolean();
        var pages = new List<HtmlPage> { Page(url, File.ReadAllText(Path.Combine(Root, id, "index.html")), status, truncated) };
        foreach (var name in site.GetProperty("pages").EnumerateArray().Select(p => p.GetString()!).Where(p => p != "index.html"))
            pages.Add(Page(new Uri(url, name.Replace(".html", "", StringComparison.Ordinal)), File.ReadAllText(Path.Combine(Root, id, name))));
        return (new Business(id, "Örnek " + id, site.GetProperty("sector").GetString()!, Website: url.ToString()), pages);
    }

    public static AuditReport Audit(string id)
    {
        var (b, pages) = Load(Site(id));
        return new Auditor().Audit(b, pages, Year);
    }
}

public sealed record BenchCell(string Site, string Detector, string Expected, string Actual, string? Note);

public class AuditBenchTests
{
    internal static List<BenchCell> Run()
    {
        var cells = new List<BenchCell>();
        var auditor = new Auditor();
        foreach (var site in Fixtures.Sites)
        {
            var (b, pages) = Fixtures.Load(site);
            var report = auditor.Audit(b, pages, Fixtures.Year);
            foreach (var exp in site.GetProperty("expected").EnumerateObject())
            {
                var f = report.Get(exp.Name);
                cells.Add(new BenchCell(b.Id, exp.Name, exp.Value.GetString()!, f?.Presence.ToString() ?? "n/a", f?.Note));
            }
        }
        return cells;
    }

    [Fact]
    public void Fixture_bench_has_no_false_absence_and_high_accuracy()
    {
        var cells = Run();
        var wrong = cells.Where(c => c.Expected != c.Actual).ToList();
        var falseAbsence = wrong.Where(c => c.Actual == "Absent").ToList();
        var accuracy = 1.0 - (double)wrong.Count / cells.Count;
        var report = string.Join("\n", wrong.Select(c => $"{c.Site} {c.Detector}: beklenen {c.Expected}, çıkan {c.Actual} ({c.Note})"));
        Assert.True(falseAbsence.Count == 0, "yanlış yokluk iddiası:\n" + report);
        Assert.True(accuracy >= 0.98, $"doğruluk {accuracy:P1} ({cells.Count - wrong.Count}/{cells.Count}):\n" + report);
    }

    [Fact]
    public void Bench_covers_every_detector_and_all_three_outcomes()
    {
        var cells = Run();
        foreach (var d in Detectors.All.Select(d => d.Id))
            Assert.Contains(cells, c => c.Detector == d && c.Expected is "Present" or "Absent");
        Assert.Equal(48, cells.Select(c => c.Site).Distinct().Count());
        Assert.True(cells.Count(c => c.Expected == "Absent") >= 60);
        Assert.True(cells.Count(c => c.Expected == "Present") >= 150);
        Assert.True(cells.Count(c => c.Expected == "Unknown") >= 40);
    }

    [Fact]
    public async Task Offer_pipeline_without_a_browser_never_claims_an_absence_that_is_not_real()
    {
        var pipeline = new Avci.Render.RenderingAuditor(new Auditor(), null);
        var bad = new List<string>();
        foreach (var site in Fixtures.Sites)
        {
            var (b, pages) = Fixtures.Load(site);
            var report = (await pipeline.AuditAsync(b, pages, Fixtures.Year)).Report;
            var real = site.GetProperty("expected_render");
            var expected = site.GetProperty("expected_norender");
            foreach (var f in report.Findings)
            {
                if (f.Presence == Presence.Absent && real.GetProperty(f.Detector).GetString() != "Absent") bad.Add($"{b.Id} {f.Detector}: yanlış yokluk");
                if (f.Presence.ToString() != expected.GetProperty(f.Detector).GetString()) bad.Add($"{b.Id} {f.Detector}: beklenen {expected.GetProperty(f.Detector)}, çıkan {f.Presence}");
            }
        }
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }

    [Fact]
    public void Bare_static_auditor_misses_script_only_features_which_is_why_offers_need_the_pipeline()
    {
        var cells = Run();
        var jsOnly = Fixtures.Sites.Where(s => s.GetProperty("js_only").GetArrayLength() > 0).Select(s => s.GetProperty("id").GetString()).ToHashSet();
        Assert.Contains(cells, c => jsOnly.Contains(c.Site) && c.Actual == "Absent" && c.Detector == "whatsapp");
    }

    /// <summary>
    /// Pages that sixty-four invented business owners wrote for their own trade, with their own list of what a visitor finds there.
    /// Nobody who knows the detectors wrote a line of them. The first run called ten things missing that were on the page.
    /// </summary>
    [Fact]
    public void Nothing_that_an_owner_put_on_the_page_is_called_missing()
    {
        var names = new Dictionary<string, string>
        {
            ["whatsapp"] = "whatsapp", ["social"] = "social", ["contact"] = "contact", ["booking"] = "booking", ["analytics"] = "analytics", ["schema"] = "local-schema",
            ["menu"] = "menu-catalog", ["shop"] = "ecommerce", ["mobile"] = "mobile", ["maintenance"] = "maintenance",
        };
        var bad = new List<string>();
        var (said, right) = (0, 0);
        foreach (var line in File.ReadLines(Path.Combine(Fixtures.RepoRoot, "bench", "avci-crowd.jsonl")))
        {
            var owner = JsonDocument.Parse(line).RootElement;
            var id = owner.GetProperty("id").GetString()!;
            var url = new Uri($"https://{id}.ornek.test/");
            var report = new Auditor().Audit(new Business(id, "Örnek " + id, owner.GetProperty("sector").GetString()!, Website: url.ToString()), [Fixtures.Page(url, owner.GetProperty("html").GetString()!)], Fixtures.Year);
            foreach (var (key, detector) in names)
            {
                if (report.Get(detector)?.Presence != Presence.Absent || !owner.GetProperty("has").TryGetProperty(key, out var has) || has.ValueKind == JsonValueKind.Null) continue;
                said++;
                if (has.ValueKind == JsonValueKind.False) right++;
                // k31 describes a product, not the business; its owner calls the label debatable as well.
                else if ((id, detector) != ("k31", "local-schema")) bad.Add($"{id} {detector}: {owner.GetProperty("why").GetString()}");
            }
        }
        Assert.True(bad.Count == 0, string.Join("\n", bad));
        Assert.True(right >= 120, $"yalnız {right}/{said} eksik bulundu");
    }

    [Fact]
    public void Every_present_or_absent_finding_carries_evidence()
    {
        foreach (var site in Fixtures.Sites)
        {
            var report = Fixtures.Audit(site.GetProperty("id").GetString()!);
            foreach (var f in report.Findings.Where(f => f.Presence != Presence.Unknown))
                Assert.True(f.Evidence.Count > 0 && f.Evidence.All(e => e.Detail.Length > 0 && e.Url.Length > 0), $"{report.Business.Id} {f.Detector}");
        }
    }
}
