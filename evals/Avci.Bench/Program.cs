using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Avci.Audit;
using Avci.Core;
using Avci.Fetch;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
var repo = FindRoot();
var root = Path.Combine(repo, "bench", "avci-sites");
var truth = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "truth.json"))).RootElement;
var year = truth.GetProperty("year").GetInt32();
var auditor = new Auditor();
var rows = new List<(string Site, string Detector, string Expected, string Actual, string? Note)>();
var sw = Stopwatch.StartNew();
foreach (var site in truth.GetProperty("sites").EnumerateArray())
{
    var id = site.GetProperty("id").GetString()!;
    var url = new Uri(site.GetProperty("url").GetString()!);
    var pages = new List<HtmlPage> { Page(url, File.ReadAllText(Path.Combine(root, id, "index.html")), site.GetProperty("status").GetInt32(), site.GetProperty("truncated").GetBoolean()) };
    foreach (var name in site.GetProperty("pages").EnumerateArray().Select(p => p.GetString()!).Where(p => p != "index.html"))
        pages.Add(Page(new Uri(url, name.Replace(".html", "", StringComparison.Ordinal)), File.ReadAllText(Path.Combine(root, id, name)), 200, false));
    var report = auditor.Audit(new Business(id, id, site.GetProperty("sector").GetString()!, Website: url.ToString()), pages, year);
    foreach (var exp in site.GetProperty("expected").EnumerateObject())
    {
        var f = report.Get(exp.Name);
        rows.Add((id, exp.Name, exp.Value.GetString()!, f?.Presence.ToString() ?? "n/a", f?.Note));
    }
}
var elapsed = sw.Elapsed;
var scored = rows.Where(r => r.Expected != "n/a").ToList();
var wrong = rows.Where(r => r.Expected != r.Actual).ToList();
var falseAbsent = wrong.Count(r => r.Actual == "Absent");
var falsePresent = wrong.Count(r => r.Actual == "Present");
var expAbsent = scored.Count(r => r.Expected == "Absent");
var absentRecall = expAbsent == 0 ? 1 : (double)scored.Count(r => r.Expected == "Absent" && r.Actual == "Absent") / expAbsent;
var sb = new StringBuilder();
sb.AppendLine("# AVCI.NET dedektör bench'i").AppendLine();
sb.AppendLine(CultureInfo.InvariantCulture, $"{truth.GetProperty("sites").GetArrayLength()} sentetik site (`bench/avci-sites`, üretici `tools/avci_fixtures.py`), {Detectors.All.Count} dedektör, {rows.Count} hücre ({scored.Count} puanlanan, {rows.Count - scored.Count} sektöre uymayan). Süre {elapsed.TotalMilliseconds:0} ms.").AppendLine();
sb.AppendLine("| Ölçüt | Sonuç | Hedef |");
sb.AppendLine("|---|---|---|");
sb.AppendLine(CultureInfo.InvariantCulture, $"| Yanlış yokluk iddiası | **{falseAbsent}** | 0 |");
sb.AppendLine(CultureInfo.InvariantCulture, $"| Doğruluk | **{1.0 - (double)wrong.Count / rows.Count:P1}** ({rows.Count - wrong.Count}/{rows.Count}) | ≥ %98 |");
sb.AppendLine(CultureInfo.InvariantCulture, $"| Yokluk recall | {absentRecall:P1} ({scored.Count(r => r.Expected == "Absent" && r.Actual == "Absent")}/{expAbsent}) | ≥ %95 |");
sb.AppendLine(CultureInfo.InvariantCulture, $"| Yanlış var iddiası | {falsePresent} | — |");
sb.AppendLine(CultureInfo.InvariantCulture, $"| Beklenen Unknown (kanıtla karar verilemez) | {scored.Count(r => r.Expected == "Unknown")} | — |").AppendLine();
sb.AppendLine("| Dedektör | Var | Yok | Bilinmiyor | Hata |");
sb.AppendLine("|---|---|---|---|---|");
foreach (var g in rows.GroupBy(r => r.Detector))
    sb.AppendLine(CultureInfo.InvariantCulture, $"| {g.Key} | {g.Count(r => r.Actual == "Present")} | {g.Count(r => r.Actual == "Absent")} | {g.Count(r => r.Actual == "Unknown")} | {g.Count(r => r.Expected != r.Actual)} |");
sb.AppendLine();
if (wrong.Count > 0)
{
    sb.AppendLine("Hatalı hücreler:").AppendLine();
    foreach (var w in wrong) sb.AppendLine(CultureInfo.InvariantCulture, $"- {w.Site} `{w.Detector}`: beklenen {w.Expected}, çıkan {w.Actual} ({w.Note})");
}
Console.WriteLine(sb.ToString());
File.WriteAllText(Path.Combine(repo, "evals", "avci-audit-bench.md"), sb.ToString());
return falseAbsent == 0 ? 0 : 1;

static HtmlPage Page(Uri url, string html, int status, bool truncated) =>
    HtmlPage.Parse(new PageSnapshot(url, url, status, "text/html", new Dictionary<string, string>(), html, [], TimeSpan.FromMilliseconds(120), Encoding.UTF8.GetByteCount(html), truncated));

static string FindRoot()
{
    for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        if (File.Exists(Path.Combine(d.FullName, "AgentKit.slnx"))) return d.FullName;
    throw new InvalidOperationException("Depo kökü bulunamadı");
}
