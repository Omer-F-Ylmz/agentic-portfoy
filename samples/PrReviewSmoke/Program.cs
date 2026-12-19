using System.Globalization;
using System.Text;
using System.Text.Json;
using PrReview.Agent;
using PrReview.Analyzers;
using PrReview.Core;

var root = FindRoot();
if (args.Length > 0 && args[0] == "--testgen")
    return await TestGenSmoke.RunAsync(root, args.Length > 1 ? args[1..] : ["B17", "B16", "B12", "C01"]);
var ids = args.Length > 0 ? args : ["B05", "B10", "C01"];
var report = new StringBuilder();
report.AppendLine("# PrReview canlı smoke").AppendLine();
report.AppendLine(CultureInfo.InvariantCulture, $"Tarih: {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC · model zinciri: ücretsiz sağlayıcılar (AgentKit) · analizör: süreç içi Roslyn").AppendLine();
report.AppendLine("| PR | Beklenen | Tutulan bulgu | Eşleşme | Reddedilen | Token | Süre | Araçlar |");
report.AppendLine("|---|---|---|---|---|---|---|---|");
var details = new StringBuilder();
var passed = 0;

foreach (var id in ids)
{
    var patch = File.ReadAllText(Path.Combine(root, "bench", "prs", id, "change.patch"));
    var expected = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "bench", "prs", id, "expected.json"))).RootElement;
    var files = UnifiedDiffParser.Parse(patch);
    var baseSources = new List<(string, string)>();
    var headSources = new List<(string, string)>();
    foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "bench", "Ledger"), "*.cs"))
    {
        var rel = "bench/Ledger/" + Path.GetFileName(file);
        var text = File.ReadAllText(file).Replace("\r\n", "\n", StringComparison.Ordinal);
        var diff = files.FirstOrDefault(f => f.OldPath == rel);
        baseSources.Add((rel, text));
        headSources.Add((rel, diff is null ? text : DiffApplier.Apply(diff, text)));
    }
    using var head = CodeContext.FromSources(headSources);
    using var baseCtx = CodeContext.FromSources(baseSources);
    var index = new DiffIndex(files);
    var changed = files.Where(f => f.NewPath is not null).Select(f => f.NewPath!).ToList();
    var headDiags = await CompilerDiagnostics.CollectAsync(head, changed);
    var baseDiags = await CompilerDiagnostics.CollectAsync(baseCtx, files.Where(f => f.OldPath is not null).Select(f => f.OldPath!));
    var headLines = new Dictionary<string, IReadOnlyList<string>?>();
    var baseLines = new Dictionary<string, IReadOnlyList<string>?>();
    foreach (var p in changed) headLines[p] = await head.LinesAsync(p);
    foreach (var p in files.Where(f => f.OldPath is not null).Select(f => f.OldPath!)) baseLines[p] = await baseCtx.LinesAsync(p);
    var analyzer = DiagnosticMapper.ToFindings(headDiags, index, p => headLines.GetValueOrDefault(p), baseDiags, p => baseLines.GetValueOrDefault(p));

    var agent = new ReviewAgent(ReviewModels.Create(), new ReviewOptions(MaxTokens: 60_000));
    var title = expected.GetProperty("title").GetString();
    var result = await agent.ReviewAsync(new ReviewInput(files, head, analyzer, title));

    var bugs = expected.GetProperty("bugs").EnumerateArray().ToList();
    var hits = bugs.Count(b => result.Kept.Any(k => k.Path == b.GetProperty("file").GetString()
        && Math.Abs(k.Line - b.GetProperty("line").GetInt32()) <= 3 && k.Category == b.GetProperty("category").GetString()));
    var ok = bugs.Count == 0 ? result.Kept.Count == 0 : hits == bugs.Count;
    if (ok && result.Error is null) passed++;
    var expectText = bugs.Count == 0 ? "temiz" : string.Join("; ", bugs.Select(b => $"{b.GetProperty("line").GetInt32()} {b.GetProperty("category").GetString()}"));
    var keptText = result.Kept.Count == 0 ? "—" : string.Join("; ", result.Kept.Select(k => $"{k.Line} {k.Category} ({k.Source})"));
    var rejectedText = result.Rejected.Count == 0 ? "—" : string.Join(", ", result.Rejected.GroupBy(r => r.Reason).Select(g => $"{g.Key}×{g.Count()}"));
    report.AppendLine(CultureInfo.InvariantCulture,
        $"| {id} | {expectText} | {keptText} | {(ok ? "evet" : "hayır")}{(result.Error is null ? "" : " (hata)")} | {rejectedText} | {result.TokensUsed} | {result.Elapsed.TotalSeconds:0.0} sn | {result.ToolsCalled.Count} |");
    details.AppendLine(CultureInfo.InvariantCulture, $"## {id} — {title}").AppendLine();
    if (result.Error is not null) details.AppendLine(CultureInfo.InvariantCulture, $"Hata: `{result.Error}`").AppendLine();
    if (result.BudgetExhausted) details.AppendLine("Token bütçesi bitti.").AppendLine();
    foreach (var k in result.Kept)
        details.AppendLine(CultureInfo.InvariantCulture, $"- **{k.Severity} {k.Category}** `{k.Path}:{k.Line}` ({k.Source}, güven {k.Confidence:0.00}): {k.Message}  \n  kanıt: `{k.Evidence}`");
    foreach (var r in result.Rejected)
        details.AppendLine(CultureInfo.InvariantCulture, $"- reddedildi ({r.Reason}): `{r.Finding.Path}:{r.Finding.Line}` {r.Finding.Category} — {r.Finding.Message}");
    details.AppendLine(CultureInfo.InvariantCulture, $"- araçlar: {string.Join(", ", result.ToolsCalled)}").AppendLine();
    Console.WriteLine($"{id}: {(ok ? "OK" : "MISS")} kept={result.Kept.Count} rejected={result.Rejected.Count} tokens={result.TokensUsed} {result.Elapsed.TotalSeconds:0.0}s {result.Error}");
}

report.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"Sonuç: {passed}/{ids.Length} PR beklenenle eşleşti.").AppendLine();
report.Append(details);
var outPath = Path.Combine(root, "evals", args.Length > 0 ? "prreview-smoke-partial.md" : "prreview-smoke.md");
File.WriteAllText(outPath, report.ToString());
Console.WriteLine($"SONUC: {passed}/{ids.Length} -> {outPath}");
return 0;

static string FindRoot()
{
    for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        if (File.Exists(Path.Combine(d.FullName, "AgentKit.slnx"))) return d.FullName;
    throw new InvalidOperationException("Depo kökü bulunamadı");
}
