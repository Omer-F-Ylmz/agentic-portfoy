using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using PrReview.Core;
using PrReview.TestGen;

namespace PrReview.Cli;

public static partial class Output
{
    public static string Markdown(PipelineResult r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var sb = new StringBuilder();
        sb.AppendLine("# PR inceleme raporu").AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"Bulgu: **{r.Review.Kept.Count}** · reddedilen: {r.Review.Rejected.Count} · token: {r.Review.TokensUsed} · süre: {r.Elapsed.TotalSeconds:0.0} sn");
        if (r.Review.Error is not null) sb.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"> Model hatası: `{Clean(r.Review.Error)}` — yalnız analizör bulguları gösteriliyor.");
        if (r.Review.BudgetExhausted) sb.AppendLine().AppendLine("> Token bütçesi bitti; inceleme yarım kalmış olabilir.");
        if (r.Review.InjectionSignals.Count > 0) sb.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"> PR içeriğinde talimat enjeksiyonu işaretleri: {string.Join(", ", r.Review.InjectionSignals)}");
        foreach (var w in r.Warnings) sb.AppendLine().AppendLine("> " + Clean(w));
        sb.AppendLine();
        if (r.Review.Kept.Count == 0) sb.AppendLine("Bulgu yok.").AppendLine();
        foreach (var f in r.Review.Kept)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"## {f.Severity} · {string.Join(" + ", f.AllCategories)} · `{f.Path}:{f.Line}`").AppendLine();
            sb.AppendLine(Clean(f.Message)).AppendLine();
            sb.AppendLine("```csharp").AppendLine(f.Evidence.Replace("```", "'''", StringComparison.Ordinal)).AppendLine("```");
            if (!string.IsNullOrWhiteSpace(f.Suggestion)) sb.AppendLine().AppendLine("Öneri: " + Clean(f.Suggestion));
            sb.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"<sub>kaynak: {f.Source} · güven {f.Confidence:0.00}</sub>").AppendLine();
        }
        foreach (var t in r.Tests)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"## Önerilen testler — `{t.Project}`").AppendLine();
            foreach (var s in t.Result.Suggestions)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"### {Clean(s.ClassName)}: {s.Verdict}{(s.Verdict == TestVerdict.Regression ? $" ({s.KilledMutants}/{s.TotalMutants} mutant)" : "")}").AppendLine();
                if (s.Accepted || s.Verdict == TestVerdict.BehaviorChange)
                    sb.AppendLine("```csharp").AppendLine(s.Code.Trim().Replace("```", "'''", StringComparison.Ordinal)).AppendLine("```").AppendLine();
            }
        }
        return sb.ToString();
    }

    public static string Json(PipelineResult r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var doc = new
        {
            findings = r.Review.Kept,
            rejected = r.Review.Rejected.Select(x => new { reason = x.Reason.ToString(), x.Finding }),
            tests = r.Tests.Select(t => new { t.Project, suggestions = t.Result.Suggestions.Select(s => new { s.ClassName, verdict = s.Verdict.ToString(), s.Accepted, s.KilledMutants, s.TotalMutants, s.Code }) }),
            tokens = r.Review.TokensUsed,
            seconds = Math.Round(r.Elapsed.TotalSeconds, 1),
            error = r.Review.Error,
            injectionSignals = r.Review.InjectionSignals,
            warnings = r.Warnings,
        };
        return JsonSerializer.Serialize(doc, JsonOptions);
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    public static string Sarif(PipelineResult r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var results = new JsonArray();
        foreach (var f in r.Review.Kept)
        {
            results.Add(new JsonObject
            {
                ["ruleId"] = "prr/" + f.Category,
                ["level"] = f.Severity >= Severity.High ? "error" : f.Severity == Severity.Medium ? "warning" : "note",
                ["message"] = new JsonObject { ["text"] = f.Message + (f.Suggestion is null ? "" : " Öneri: " + f.Suggestion) },
                ["locations"] = new JsonArray(new JsonObject
                {
                    ["physicalLocation"] = new JsonObject
                    {
                        ["artifactLocation"] = new JsonObject { ["uri"] = f.Path },
                        ["region"] = new JsonObject { ["startLine"] = f.Line },
                    },
                }),
                ["properties"] = new JsonObject { ["source"] = f.Source, ["confidence"] = f.Confidence },
            });
        }
        var sarif = new JsonObject
        {
            ["$schema"] = "https://json.schemastore.org/sarif-2.1.0.json",
            ["version"] = "2.1.0",
            ["runs"] = new JsonArray(new JsonObject
            {
                ["tool"] = new JsonObject { ["driver"] = new JsonObject { ["name"] = "prr", ["informationUri"] = "https://github.com/Omer-F-Ylmz/agentic-portfoy" } },
                ["results"] = results,
            }),
        };
        return sarif.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>GitHub "create review" body. Comments go on RIGHT-side lines that are inside the diff.</summary>
    public static JsonObject GitHubReview(PipelineResult r, string commitSha)
    {
        ArgumentNullException.ThrowIfNull(r);
        ArgumentException.ThrowIfNullOrEmpty(commitSha);
        var comments = new JsonArray();
        foreach (var f in r.Review.Kept)
        {
            var body = $"**{f.Severity} · {string.Join(" + ", f.AllCategories)}** — {Clean(f.Message)}" + (string.IsNullOrWhiteSpace(f.Suggestion) ? "" : $"\n\nÖneri: {Clean(f.Suggestion)}") + $"\n\n<sub>prr · {f.Source}</sub>";
            comments.Add(new JsonObject { ["path"] = f.Path, ["line"] = f.Line, ["side"] = "RIGHT", ["body"] = body });
        }
        return new JsonObject
        {
            ["commit_id"] = commitSha,
            ["event"] = "COMMENT",
            ["body"] = $"prr: {r.Review.Kept.Count} bulgu (otomatik inceleme; onay değildir).",
            ["comments"] = comments,
        };
    }

    /// <summary>Strips mentions, HTML and image/link syntax that model text could use to ping people or load remote content.</summary>
    public static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var s = Html().Replace(Secrets.Redact(text), "");
        s = Mention().Replace(s, m => m.Value.Replace("@", "@\u200b", StringComparison.Ordinal));
        s = ImageOrLink().Replace(s, m => m.Groups["text"].Value);
        return s.Length > 2000 ? s[..2000] : s;
    }

    [GeneratedRegex(@"<[^>]{1,200}>", RegexOptions.CultureInvariant)]
    private static partial Regex Html();

    [GeneratedRegex(@"(?<![\w`])@[A-Za-z0-9][A-Za-z0-9-]{0,38}(/[A-Za-z0-9_.-]+)?", RegexOptions.CultureInvariant)]
    private static partial Regex Mention();

    [GeneratedRegex(@"!?\[(?<text>[^\]]{0,200})\]\([^)]{0,500}\)", RegexOptions.CultureInvariant)]
    private static partial Regex ImageOrLink();
}
