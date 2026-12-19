using System.Globalization;
using System.Text;
using System.Text.Json;
using PrReview.Agent;
using PrReview.Core;
using PrReview.TestGen;

internal static class TestGenSmoke
{
    public static async Task<int> RunAsync(string root, string[] ids)
    {
        var report = new StringBuilder();
        report.AppendLine("# PrReview test üretimi — canlı smoke").AppendLine();
        report.AppendLine(CultureInfo.InvariantCulture, $"Tarih: {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC · ücretsiz model zinciri · her öneri ayrı çalışma kopyasında derlenip koşuldu, en fazla 6 mutant").AppendLine();
        report.AppendLine("| PR | Tür | Öneri | Kabul | Kararlar | Mutant öldürme | Token | Süre |");
        report.AppendLine("|---|---|---|---|---|---|---|---|");
        var details = new StringBuilder();
        foreach (var id in ids)
        {
            var dir = Path.Combine(root, "bench", "prs", id);
            var expected = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "expected.json"))).RootElement;
            var seeded = expected.GetProperty("seeded").GetBoolean();
            var files = UnifiedDiffParser.Parse(File.ReadAllText(Path.Combine(dir, "change.patch")));
            var heads = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var f in files.Where(f => f.NewPath is not null))
                heads[f.NewPath!] = DiffApplier.Apply(f, File.ReadAllText(Path.Combine(root, (f.OldPath ?? f.NewPath!).Replace('/', Path.DirectorySeparatorChar))).Replace("\r\n", "\n", StringComparison.Ordinal));
            var headProject = ProjectSnapshot.FromDirectory(root, "bench/Ledger/Ledger.csproj", heads);
            var baseProject = ProjectSnapshot.FromDirectory(root, "bench/Ledger/Ledger.csproj");
            using var ctx = CodeContext.FromSources(headProject.Files.Where(kv => kv.Key.EndsWith(".cs", StringComparison.Ordinal)).Select(kv => (kv.Key, kv.Value)));
            using var gen = new TestGenerator(ReviewModels.Create(), new TestGenOptions(MaxMutants: 6));
            var result = await gen.RunAsync(new TestGenInput(files, ctx, headProject, baseProject));
            var accepted = result.Suggestions.Where(s => s.Accepted).ToList();
            var verdicts = result.Suggestions.Count == 0 ? "—" : string.Join(", ", result.Suggestions.Select(s => s.Verdict));
            var kills = result.Suggestions.Where(s => s.Verdict == TestVerdict.Regression).Select(s => $"{s.KilledMutants}/{s.TotalMutants}");
            report.AppendLine(CultureInfo.InvariantCulture,
                $"| {id} | {(seeded ? "hatalı" : "temiz")} | {result.Suggestions.Count} | {accepted.Count} | {verdicts} | {(kills.Any() ? string.Join(" ", kills) : "—")} | {result.TokensUsed} | {result.Elapsed.TotalSeconds:0} sn |");
            details.AppendLine(CultureInfo.InvariantCulture, $"## {id} — {expected.GetProperty("title").GetString()}").AppendLine();
            if (result.Error is not null) details.AppendLine(CultureInfo.InvariantCulture, $"Hata: `{result.Error}`").AppendLine();
            foreach (var s in result.Suggestions)
            {
                details.AppendLine(CultureInfo.InvariantCulture, $"### {s.ClassName}: {s.Verdict}{(s.Verdict == TestVerdict.Regression ? $" ({s.KilledMutants}/{s.TotalMutants} mutant)" : "")}").AppendLine();
                details.AppendLine("```csharp").AppendLine(s.Code.Trim()).AppendLine("```").AppendLine();
                if (!s.Accepted && s.Log is { Length: > 0 }) details.AppendLine("```").AppendLine(s.Log.Trim()[..Math.Min(600, s.Log.Trim().Length)]).AppendLine("```").AppendLine();
            }
            Console.WriteLine($"{id}: suggestions={result.Suggestions.Count} accepted={accepted.Count} [{verdicts}] tokens={result.TokensUsed} {result.Elapsed.TotalSeconds:0}s {result.Error}");
        }
        report.AppendLine().Append(details);
        var outPath = Path.Combine(root, "evals", "prreview-testgen-smoke.md");
        await File.WriteAllTextAsync(outPath, report.ToString());
        Console.WriteLine("SONUC -> " + outPath);
        return 0;
    }
}
