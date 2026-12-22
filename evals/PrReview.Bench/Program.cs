using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Omer.AgentKit;
using PrReview.Agent;
using PrReview.Cli;
using PrReview.Core;
using PrReview.TestGen;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
var root = FindRoot();
if (args.Contains("--perf")) return Perf.Run(root);

var offline = args.Contains("--offline");
var withTests = args.Contains("--tests");
var mode = args.SkipWhile(a => a != "--analyzers").Skip(1).FirstOrDefault() switch
{
    "inproc" => AnalyzerMode.InProcess,
    "none" => AnalyzerMode.None,
    _ => AnalyzerMode.Build,
};
// Keeps what the model said, for the demo page: --record <folder>
var record = args.SkipWhile(a => a != "--record").Skip(1).FirstOrDefault();
var ids = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal) && a is not ("inproc" or "none" or "build") && a != record).ToList();
var prDirs = Directory.EnumerateDirectories(Path.Combine(root, "bench", "prs")).Select(Path.GetFileName).Order(StringComparer.Ordinal)
    .Where(id => ids.Count == 0 || ids.Contains(id!)).ToList();
string[] escaped = ["B08", "B09", "B10", "B11", "B12", "B16", "B17", "B20"];

var commit = (await Sources.RunAsync("git", root, ["rev-parse", "--short", "HEAD"])).Out.Trim();
var rows = new List<Row>();
foreach (var id in prDirs)
{
    var dir = Path.Combine(root, "bench", "prs", id!);
    var expected = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "expected.json"))).RootElement;
    var bugs = expected.GetProperty("bugs").EnumerateArray()
        .Select(b => new Bug(b.GetProperty("file").GetString()!, b.GetProperty("line").GetInt32(), b.GetProperty("category").GetString()!)).ToList();
    var change = ChangeSet.FromPatch(root, File.ReadAllText(Path.Combine(dir, "change.patch")), expected.GetProperty("title").GetString());
    var model = ReviewModels.Create(offline ? "offline" : null);
    using var recorder = new RecordingChatClient(model);
    var pipeline = new ReviewPipeline(recorder, new PipelineOptions(mode, withTests && escaped.Contains(id), "bench",
        TestGen: new TestGenOptions(MaxMutants: 6)), ReviewModels.CreateForTests(offline ? "offline" : null));
    var sw = Stopwatch.StartNew();
    PipelineResult result;
    try
    {
        result = await pipeline.RunAsync(change);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        Console.WriteLine($"{id}: HATA {ex.GetType().Name}: {ex.Message}");
        rows.Add(new Row(id!, bugs, [], 0, sw.Elapsed.TotalSeconds, null, ex.GetType().Name, [], [], 0));
        continue;
    }
    var provider = (model as LlmRouter)?.LastProvider ?? (offline ? "offline" : "?");
    if (record is not null && result.Review.Error is null)
    {
        Directory.CreateDirectory(record);
        File.WriteAllText(Path.Combine(record, id + ".json"), JsonSerializer.Serialize(new Recording(recorder.LastModel ?? provider, DateTime.UtcNow.ToString("yyyy-MM-dd"), recorder.Turns), Recording.Json));
    }
    var testVerdicts = result.Tests.SelectMany(t => t.Result.Suggestions).Select(s => s.Verdict.ToString())
        .Concat(result.Tests.Where(t => t.Result.Error is not null).Select(t => "Error:" + t.Result.Error![..Math.Min(300, t.Result.Error!.Length)]))
        .Concat(result.Tests.Where(t => t.Result.Error is null && t.Result.Suggestions.Count == 0).Select(_ => "NoProposal")).ToList();
    var row = new Row(id!, bugs, [.. result.Review.Kept.Select(k => new Kept(k.Path, k.Line, string.Join('+', k.AllCategories), k.Source, k.Severity.ToString()))],
        result.Review.TokensUsed + result.Tests.Sum(t => t.Result.TokensUsed), result.Elapsed.TotalSeconds, provider, result.Review.Error,
        testVerdicts, [.. result.Review.Rejected.Select(r => r.Reason.ToString())], result.AnalyzerTime.TotalSeconds);
    rows.Add(row);
    Console.WriteLine($"{id}: kept={row.Kept.Count} hit={row.StrictHits}/{bugs.Count} tokens={row.Tokens} {row.Seconds:0}s {provider} {row.Error} [{string.Join(",", testVerdicts)}]");
}

var report = Report.Build(rows, commit, offline, mode, withTests);
var reportPath = Path.Combine(root, "evals", "prreview-bench-report.md");
var previous = File.Exists(reportPath) ? File.ReadAllText(reportPath) : "# PrReview bench raporu\n\nHer koşu en üste eklenir; eski koşular silinmez.\n";
var marker = "\n## ";
var cut = previous.IndexOf(marker, StringComparison.Ordinal);
var head = cut < 0 ? previous.TrimEnd() + "\n" : previous[..cut] + "\n";
var tail = cut < 0 ? "" : previous[(cut + 1)..];
if (ids.Count == 0) File.WriteAllText(reportPath, head + "\n" + report + "\n" + tail);
var runs = Path.Combine(root, "evals", "prreview-bench-runs");
Directory.CreateDirectory(runs);
File.WriteAllText(Path.Combine(runs, $"{DateTime.UtcNow:yyyyMMdd-HHmm}-{(offline ? "offline" : "live")}{(ids.Count > 0 ? "-partial" : "")}.json"),
    JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine(report);
return 0;

static string FindRoot()
{
    for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        if (File.Exists(Path.Combine(d.FullName, "AgentKit.slnx"))) return d.FullName;
    throw new InvalidOperationException("Depo kökü bulunamadı");
}

internal sealed record Bug(string File, int Line, string Category);

internal sealed record Kept(string Path, int Line, string Category, string Source, string Severity);

internal sealed record Row(string Id, IReadOnlyList<Bug> Bugs, IReadOnlyList<Kept> Kept, long Tokens, double Seconds, string? Provider, string? Error,
    IReadOnlyList<string> TestVerdicts, IReadOnlyList<string> Rejected, double AnalyzerSeconds)
{
    public static bool Strict(Bug b, Kept k) => k.Path == b.File && Math.Abs(k.Line - b.Line) <= 3 && k.Category.Split('+').Contains(b.Category);
    public static bool Loose(Bug b, Kept k) => k.Path == b.File && Math.Abs(k.Line - b.Line) <= 3;
    public int StrictHits => Bugs.Count(b => Kept.Any(k => Strict(b, k)));
    public int LooseHits => Bugs.Count(b => Kept.Any(k => Loose(b, k)));
    public int TruePositives => Kept.Count(k => Bugs.Any(b => Strict(b, k)));
    public int LooseTruePositives => Kept.Count(k => Bugs.Any(b => Loose(b, k)));
}

internal static class Report
{
    public static string Build(List<Row> rows, string commit, bool offline, AnalyzerMode mode, bool tests)
    {
        var seeded = rows.Where(r => r.Bugs.Count > 0).ToList();
        var clean = rows.Where(r => r.Bugs.Count == 0).ToList();
        var bugs = seeded.Sum(r => r.Bugs.Count);
        var hits = seeded.Sum(r => r.StrictHits);
        var loose = seeded.Sum(r => r.LooseHits);
        var kept = rows.Sum(r => r.Kept.Count);
        var tp = rows.Sum(r => r.TruePositives);
        var ltp = rows.Sum(r => r.LooseTruePositives);
        var fpClean = clean.Sum(r => r.Kept.Count);
        var analyzerHits = seeded.Sum(r => r.Bugs.Count(b => r.Kept.Any(k => k.Source.Contains("analyzer", StringComparison.Ordinal) && Row.Strict(b, k))));
        var agentOnly = seeded.Sum(r => r.Bugs.Count(b => r.Kept.Any(k => k.Source == "agent" && Row.Strict(b, k)) && !r.Kept.Any(k => k.Source.Contains("analyzer", StringComparison.Ordinal) && Row.Strict(b, k))));
        var secs = rows.Select(r => r.Seconds).Order().ToList();
        var toks = rows.Select(r => (double)r.Tokens).Order().ToList();
        var revealing = rows.Count(r => r.TestVerdicts.Contains("BugRevealing"));
        var testedPrs = rows.Count(r => r.TestVerdicts.Count > 0);
        double Pct(double a, double b) => b == 0 ? 0 : 100.0 * a / b;
        var providers = string.Join(", ", rows.Select(r => r.Provider).Where(p => p is not null).GroupBy(p => p).Select(g => $"{g.Key}×{g.Count()}"));
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"## Koşu {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC — {(offline ? "çevrimdışı (yalnız analizör)" : "canlı")} · analizör {mode} · commit {commit}").AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"Model: {(offline ? "yok" : $"AgentKit ücretsiz zinciri, sıcaklık 0.1 ({providers})")} · {rows.Count} PR · eşleşme: aynı dosya, ±3 satır, aynı kategori").AppendLine();
        sb.AppendLine("| Ölçüt | Sonuç | Hedef |");
        sb.AppendLine("|---|---|---|");
        sb.AppendLine(CultureInfo.InvariantCulture, $"| Recall (kategori dahil) | **{hits}/{bugs} (%{Pct(hits, bugs):0})** | ≥ %70 |");
        sb.AppendLine(CultureInfo.InvariantCulture, $"| Recall (yalnız konum) | {loose}/{bugs} (%{Pct(loose, bugs):0}) | — |");
        sb.AppendLine(CultureInfo.InvariantCulture, $"| Precision (kategori dahil) | **{tp}/{kept} (%{Pct(tp, kept):0})** | ≥ %75 |");
        sb.AppendLine(CultureInfo.InvariantCulture, $"| Precision (yalnız konum) | {ltp}/{kept} (%{Pct(ltp, kept):0}) | — |");
        sb.AppendLine(CultureInfo.InvariantCulture, $"| Temiz PR'larda yanlış pozitif | **{fpClean}** ({clean.Count} PR) | ≤ 3 |");
        sb.AppendLine(CultureInfo.InvariantCulture, $"| Analizörün yakaladığı / yalnız ajanın yakaladığı | {analyzerHits} / {agentOnly} | — |");
        if (tests) sb.AppendLine(CultureInfo.InvariantCulture, $"| Hatayı kanıtlayan test (testlerden kaçan hatalarda) | {revealing}/{testedPrs} | — |");
        if (secs.Count > 0)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"| Süre p50 / p95 | {Percentile(secs, 50):0.0} / {Percentile(secs, 95):0.0} sn | — |");
            sb.AppendLine(CultureInfo.InvariantCulture, $"| Token p50 / p95 / toplam | {Percentile(toks, 50):0} / {Percentile(toks, 95):0} / {toks.Sum():0} | — |");
        }
        sb.AppendLine(CultureInfo.InvariantCulture, $"| Hata veren PR | {rows.Count(r => r.Error is not null)} | 0 |").AppendLine();
        sb.AppendLine("<details><summary>PR bazında</summary>").AppendLine();
        sb.AppendLine("| PR | Beklenen | Tutulan (satır kategori kaynak) | Eşleşme | Testler | Token | Süre |");
        sb.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var r in rows)
        {
            var exp = r.Bugs.Count == 0 ? "temiz" : string.Join("; ", r.Bugs.Select(b => $"{b.Line} {b.Category}"));
            var k = r.Kept.Count == 0 ? "—" : string.Join("; ", r.Kept.Select(x => $"{x.Line} {x.Category} {x.Source}"));
            var m = r.Bugs.Count == 0 ? (r.Kept.Count == 0 ? "✓" : $"YP×{r.Kept.Count}") : $"{r.StrictHits}/{r.Bugs.Count}";
            sb.AppendLine(CultureInfo.InvariantCulture, $"| {r.Id} | {exp} | {k} | {m}{(r.Error is null ? "" : " (hata)")} | {(r.TestVerdicts.Count == 0 ? "—" : string.Join(", ", r.TestVerdicts))} | {r.Tokens} | {r.Seconds:0} sn |");
        }
        sb.AppendLine().AppendLine("</details>");
        return sb.ToString();
    }

    private static double Percentile(List<double> sorted, int p)
    {
        if (sorted.Count == 0) return 0;
        var idx = (int)Math.Ceiling(p / 100.0 * sorted.Count) - 1;
        return sorted[Math.Clamp(idx, 0, sorted.Count - 1)];
    }
}

internal static class Perf
{
    public static int Run(string root)
    {
        var sb = new StringBuilder();
        var big = new StringBuilder();
        for (var f = 0; f < 50; f++)
        {
            big.Append(CultureInfo.InvariantCulture, $"diff --git a/src/F{f}.cs b/src/F{f}.cs\n--- a/src/F{f}.cs\n+++ b/src/F{f}.cs\n@@ -1,1000 +1,1000 @@\n");
            for (var l = 0; l < 1000; l++)
                big.Append(l % 3 == 0 ? $"-    var x{l} = {l};\n+    var x{l} = {l + 1};\n" : $"     var y{l} = {l};\n");
        }
        var text = big.ToString();
        var lines = text.Count(c => c == '\n');
        UnifiedDiffParser.Parse(text);
        var sw = Stopwatch.StartNew();
        const int Rounds = 10;
        IReadOnlyList<FileDiff> parsed = [];
        for (var i = 0; i < Rounds; i++) parsed = UnifiedDiffParser.Parse(text);
        var parseMs = sw.Elapsed.TotalMilliseconds / Rounds;
        sw.Restart();
        var index = new DiffIndex(parsed);
        var touched = parsed.Sum(f => index.TouchedNewLines(f.Path).Count);
        var indexMs = sw.Elapsed.TotalMilliseconds;

        var dir = Path.Combine(Path.GetTempPath(), "prr-perf-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            for (var i = 0; i < 2000; i++)
            {
                var body = new StringBuilder($"namespace Perf;\npublic sealed class C{i}\n{{\n");
                for (var m = 0; m < 20; m++) body.Append(CultureInfo.InvariantCulture, $"    public int M{m}(int v) => v + {m} + new C{(i + 1) % 2000}().Shared();\n");
                body.Append("    public int Shared() => 1;\n}\n");
                File.WriteAllText(Path.Combine(dir, $"C{i}.cs"), body.ToString());
            }
            sw.Restart();
            using var ctx = CodeContext.FromDirectory(dir);
            var loadMs = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            var symbols = ctx.ChangedSymbolsAsync("C10.cs", [5, 6]).GetAwaiter().GetResult();
            var symbolMs = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            var shared = ctx.ChangedSymbolsAsync("C11.cs", [24]).GetAwaiter().GetResult();
            var refs = ctx.ReferencesAsync(shared[0], 50).GetAwaiter().GetResult();
            var refMs = sw.Elapsed.TotalMilliseconds;
            sb.AppendLine("## Performans ölçümü (Rust adayı)").AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"Makine: {Environment.ProcessorCount} çekirdek · .NET {Environment.Version} · {DateTime.UtcNow:yyyy-MM-dd}").AppendLine();
            sb.AppendLine("| İş | Boyut | Süre |");
            sb.AppendLine("|---|---|---|");
            sb.AppendLine(CultureInfo.InvariantCulture, $"| Diff ayrıştırma | {lines:N0} satır, 50 dosya | {parseMs:0.0} ms |");
            sb.AppendLine(CultureInfo.InvariantCulture, $"| Diff indeksi + değişen satırlar | {touched:N0} satır | {indexMs:0.0} ms |");
            sb.AppendLine(CultureInfo.InvariantCulture, $"| CodeContext yükleme | 2.000 dosya, 48.000 satır | {loadMs:0} ms |");
            sb.AppendLine(CultureInfo.InvariantCulture, $"| Değişen sembol bulma (ilk, semantik model) | 2 satır | {symbolMs:0} ms |");
            sb.AppendLine(CultureInfo.InvariantCulture, $"| Referans arama (tüm çözümde derleme) | {refs.Count} referans | {refMs:0} ms |");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
        Console.WriteLine(sb.ToString());
        // The folder is the repository this tool runs in.
        // nosemgrep: csharp.lang.security.filesystem.unsafe-path-combine.unsafe-path-combine
        File.WriteAllText(Path.Combine(root, "evals", "prreview-perf.md"), sb.ToString());
        return 0;
    }
}
