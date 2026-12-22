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
            sb.AppendLine(CultureInfo.InvariantCulture, $"## {f.Severity} · {string.Join(" + ", f.AllCategories)} · `{PathText(f.Path)}:{f.Line}`").AppendLine();
            sb.AppendLine(Clean(f.Message)).AppendLine();
            sb.AppendLine("```csharp").AppendLine(Printable(Secrets.Redact(f.Evidence)).Replace("```", "'''", StringComparison.Ordinal)).AppendLine("```");
            if (!string.IsNullOrWhiteSpace(f.Suggestion)) sb.AppendLine().AppendLine("Öneri: " + Clean(f.Suggestion));
            sb.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"<sub>kaynak: {f.Source} · güven {f.Confidence:0.00}</sub>").AppendLine();
        }
        foreach (var t in r.Tests)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"## Önerilen testler — `{PathText(t.Project)}`").AppendLine();
            foreach (var s in t.Result.Suggestions)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"### {Clean(s.ClassName)}: {s.Verdict}{(s.Verdict == TestVerdict.Regression ? $" ({s.KilledMutants}/{s.TotalMutants} mutant)" : "")}").AppendLine();
                if (s.Accepted || s.Verdict == TestVerdict.BehaviorChange)
                    sb.AppendLine("```csharp").AppendLine(Printable(s.Code).Trim().Replace("```", "'''", StringComparison.Ordinal)).AppendLine("```").AppendLine();
            }
        }
        return ForConsole(sb.ToString());
    }

    /// <summary>
    /// A CI runner reads commands from the log: GitHub Actions takes "::name::value" at the start of a line, and the older
    /// "##[name]" form anywhere. Text from a pull request must never become one.
    /// </summary>
    public static string ForConsole(string text) =>
        CiCommand().Replace(text, m => m.Value.EndsWith('[') ? m.Value[..^1] + "\u200b[" : m.Value[..^1] + "\u200b:");

    [GeneratedRegex(@"^[^\S\n]*::|\#\#(?:vso)?\[", RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CiCommand();

    /// <summary>The same for JSON, where an escaped character keeps the value unchanged for whoever parses it.</summary>
    private static string InertJson(string json) => json.Replace("##", "#\\u0023", StringComparison.Ordinal);

    public static string Json(PipelineResult r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var doc = new
        {
            findings = r.Review.Kept.Select(Redacted),
            rejected = r.Review.Rejected.Select(x => new { reason = x.Reason.ToString(), finding = Redacted(x.Finding) }),
            tests = r.Tests.Select(t => new { t.Project, suggestions = t.Result.Suggestions.Select(s => new { s.ClassName, verdict = s.Verdict.ToString(), s.Accepted, s.KilledMutants, s.TotalMutants, s.Code }) }),
            tokens = r.Review.TokensUsed,
            seconds = Math.Round(r.Elapsed.TotalSeconds, 1),
            error = r.Review.Error,
            injectionSignals = r.Review.InjectionSignals,
            warnings = r.Warnings,
        };
        return InertJson(JsonSerializer.Serialize(doc, JsonOptions));
    }

    private static Finding Redacted(Finding f) =>
        f with { Message = Secrets.Redact(f.Message), Evidence = Secrets.Redact(f.Evidence), Suggestion = f.Suggestion is null ? null : Secrets.Redact(f.Suggestion) };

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
                ["message"] = new JsonObject { ["text"] = Clean(f.Message) + (f.Suggestion is null ? "" : " Öneri: " + Clean(f.Suggestion)) },
                ["locations"] = new JsonArray(new JsonObject
                {
                    ["physicalLocation"] = new JsonObject
                    {
                        ["artifactLocation"] = new JsonObject { ["uri"] = string.Join('/', f.Path.Split('/').Select(Uri.EscapeDataString)) },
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
        return InertJson(sarif.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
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

    /// <summary>
    /// Makes model text inert on GitHub: no pings, no HTML, no links, no cross references to other issues. Active syntax is
    /// broken with a zero-width space and not deleted, because deleting lets the remaining pieces join into something new and
    /// also eats ordinary code such as <c>List&lt;int&gt;</c>.
    /// </summary>
    public static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var s = Printable(Secrets.Redact(text));
        s = ImageOrLink().Replace(s, m => m.Groups["text"].Value);
        s = Active().Replace(s, m => m.Value + "\u200b");
        return s.Length > 2000 ? s[..2000] : s;
    }

    /// <summary>
    /// Drops what a terminal or an editor would act on instead of showing: escape sequences and other control characters, and
    /// the invisible and text-direction characters that make code read differently from what it is.
    /// </summary>
    public static string Printable(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is '\n' or '\t') sb.Append(c);
            else if (!char.IsControl(c) && char.GetUnicodeCategory(c) is not (UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)) sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>File names come from the pull request and may hold line breaks and backticks.</summary>
    public static string PathText(string path) => Printable(path).Replace('\n', ' ').Replace('`', '\'');

    /// <summary>A tag, an entity, a mention, an issue number, a link target after "]", and bare addresses GitHub links by itself.</summary>
    [GeneratedRegex(@"<(?=[A-Za-z/!?])|&(?=[#A-Za-z])|@(?=[A-Za-z0-9])|#(?=[0-9])|\bGH-(?=[0-9])|\](?=[(\[:])|\b(?:https?|ftp):(?=//)|\bwww(?=\.)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Active();

    [GeneratedRegex(@"!?\[(?<text>[^\]]{0,200})\]\([^)]{0,500}\)", RegexOptions.CultureInvariant)]
    private static partial Regex ImageOrLink();
}
