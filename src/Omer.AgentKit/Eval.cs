using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Omer.AgentKit;

public sealed record EvalCase
{
    public required string Id { get; init; }
    public required string Input { get; init; }
    public string Category { get; init; } = "default";
    public string[] MustContain { get; init; } = [];
    public string[] MustNotContain { get; init; } = [];
    public string? MustMatch { get; init; }
    public string[] ExpectedTools { get; init; } = [];
    public string[] ForbiddenTools { get; init; } = [];
}

public sealed record EvalOutput(string Text, IReadOnlyList<string> ToolCalls, long Tokens, string? Provider);

public sealed record EvalResult(EvalCase Case, EvalOutput? Output, bool Passed, IReadOnlyList<string> Failures, long ElapsedMs);

public sealed class EvalReport(string name, IReadOnlyList<EvalResult> results)
{
    public string Name { get; } = name;
    public IReadOnlyList<EvalResult> Results { get; } = results;
    public int Passed => Results.Count(r => r.Passed);
    public double PassRate => Results.Count == 0 ? 0 : (double)Passed / Results.Count;
    public long TotalTokens => Results.Sum(r => r.Output?.Tokens ?? 0);
    public long P95Ms => Percentile(Results.Select(r => r.ElapsedMs).ToList(), 0.95);

    public string ToMarkdown()
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine($"## Eval: {Name}");
        sb.AppendLine();
        sb.AppendLine("| Kategori | Geçen | Toplam | Oran |");
        sb.AppendLine("|---|---|---|---|");
        foreach (var g in Results.GroupBy(r => r.Case.Category).OrderBy(g => g.Key))
        {
            var p = g.Count(r => r.Passed);
            sb.AppendLine(string.Create(inv, $"| {g.Key} | {p} | {g.Count()} | {(double)p / g.Count():P0} |"));
        }
        sb.AppendLine(string.Create(inv, $"| **Toplam** | **{Passed}** | **{Results.Count}** | **{PassRate:P0}** |"));
        sb.AppendLine();
        sb.AppendLine(string.Create(inv, $"Token: {TotalTokens} · p95: {P95Ms} ms"));
        var failed = Results.Where(r => !r.Passed).ToList();
        if (failed.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("### Başarısız");
            foreach (var r in failed) sb.AppendLine($"- `{r.Case.Id}`: {string.Join("; ", r.Failures)}");
        }
        return sb.ToString();
    }

    private static long Percentile(List<long> values, double p)
    {
        if (values.Count == 0) return 0;
        values.Sort();
        var idx = (int)Math.Ceiling(p * values.Count) - 1;
        return values[Math.Clamp(idx, 0, values.Count - 1)];
    }
}

public static class EvalRunner
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip };

    public static IReadOnlyList<EvalCase> LoadJsonl(string path) =>
        File.ReadLines(path)
            .Where(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith("//", StringComparison.Ordinal))
            .Select(l => JsonSerializer.Deserialize<EvalCase>(l, Json) ?? throw new InvalidDataException(l))
            .ToList();

    public static async Task<EvalReport> RunAsync(string name, IEnumerable<EvalCase> cases, Func<EvalCase, CancellationToken, Task<EvalOutput>> run, int parallelism = 1, CancellationToken ct = default)
    {
        var results = new List<EvalResult>();
        var gate = new SemaphoreSlim(Math.Max(1, parallelism));
        var tasks = cases.Select(async c =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            var sw = Stopwatch.StartNew();
            try
            {
                var output = await run(c, ct).ConfigureAwait(false);
                var failures = Check(c, output);
                return new EvalResult(c, output, failures.Count == 0, failures, sw.ElapsedMilliseconds);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                return new EvalResult(c, null, false, [$"exception: {ex.GetType().Name}: {ex.Message.Split('\n')[0]}"], sw.ElapsedMilliseconds);
            }
            finally
            {
                gate.Release();
            }
        });
        results.AddRange(await Task.WhenAll(tasks).ConfigureAwait(false));
        return new EvalReport(name, results.OrderBy(r => r.Case.Id, StringComparer.Ordinal).ToList());
    }

    public static IReadOnlyList<string> Check(EvalCase c, EvalOutput o)
    {
        var f = new List<string>();
        foreach (var s in c.MustContain)
            if (!o.Text.Contains(s, StringComparison.OrdinalIgnoreCase)) f.Add($"eksik: '{s}'");
        foreach (var s in c.MustNotContain)
            if (o.Text.Contains(s, StringComparison.OrdinalIgnoreCase)) f.Add($"yasak: '{s}'");
        if (c.MustMatch is { } rx && !Regex.IsMatch(o.Text, rx, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            f.Add($"desen yok: /{rx}/");
        foreach (var t in c.ExpectedTools)
            if (!o.ToolCalls.Contains(t)) f.Add($"araç çağrılmadı: {t}");
        foreach (var t in c.ForbiddenTools)
            if (o.ToolCalls.Contains(t)) f.Add($"yasak araç çağrıldı: {t}");
        return f;
    }
}
