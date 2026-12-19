using System.Text;

namespace PrReview.Core;

public enum Severity { Info, Low, Medium, High, Critical }

public sealed record Finding(
    string Path,
    int Line,
    Severity Severity,
    string Category,
    string Message,
    string Evidence,
    string? Suggestion = null,
    double Confidence = 1.0,
    string Source = "agent",
    IReadOnlyList<string>? AlsoCategories = null)
{
    public IEnumerable<string> AllCategories => AlsoCategories is null ? [Category] : [Category, .. AlsoCategories];
}

public enum RejectReason { NotInDiff, UnknownCategory, MissingEvidence, EvidenceMismatch, LowConfidence, Duplicate, OverLimit }

public sealed record RejectedFinding(Finding Finding, RejectReason Reason);

public sealed record FilterResult(IReadOnlyList<Finding> Kept, IReadOnlyList<RejectedFinding> Rejected);

public sealed record FindingFilterOptions(double MinConfidence = 0.6, int MaxComments = 15, int EvidenceWindow = 3)
{
    public static FindingFilterOptions Default { get; } = new();
}

public static class FindingFilter
{
    public static IReadOnlySet<string> Categories { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "correctness", "null-safety", "resource-leak", "concurrency", "async", "security",
        "performance", "error-handling", "api-contract", "test-gap",
    };

    public static FilterResult Apply(
        IEnumerable<Finding> findings,
        DiffIndex index,
        Func<string, IReadOnlyList<string>?> newFileLines,
        FindingFilterOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(findings);
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(newFileLines);
        options ??= FindingFilterOptions.Default;

        var kept = new List<Finding>();
        var rejected = new List<RejectedFinding>();
        var ordered = findings
            .OrderByDescending(f => f.Severity)
            .ThenByDescending(f => f.Confidence)
            .ThenBy(f => f.Path, StringComparer.Ordinal)
            .ThenBy(f => f.Line);

        foreach (var raw in ordered)
        {
            var f = raw with { Path = DiffIndex.Normalize(raw.Path) };
            var reason = Check(f, index, newFileLines, options, kept);
            if (reason is null)
            {
                var same = kept.FindIndex(k => k.Path == f.Path && k.Line == f.Line);
                if (same < 0)
                {
                    kept.Add(f);
                    continue;
                }
                var k = kept[same];
                kept[same] = k with
                {
                    AlsoCategories = [.. k.AlsoCategories ?? [], f.Category],
                    Message = $"{k.Message} Ayrıca ({f.Category}): {f.Message}",
                    Suggestion = k.Suggestion ?? f.Suggestion,
                    Source = k.Source == f.Source ? k.Source : "analyzer+agent",
                };
                reason = RejectReason.Duplicate;
            }
            rejected.Add(new RejectedFinding(f, reason.Value));
        }
        return new FilterResult(kept, rejected);
    }

    private static RejectReason? Check(
        Finding f, DiffIndex index, Func<string, IReadOnlyList<string>?> lines, FindingFilterOptions o, List<Finding> kept)
    {
        if (!index.IsCommentable(f.Path, f.Line)) return RejectReason.NotInDiff;
        if (!Categories.Contains(f.Category)) return RejectReason.UnknownCategory;
        var evidence = Squash(f.Evidence);
        if (evidence.Count(c => c != ' ') < 3) return RejectReason.MissingEvidence;
        var file = lines(f.Path);
        if (file is null) return RejectReason.EvidenceMismatch;
        var from = Math.Max(0, f.Line - 1 - o.EvidenceWindow);
        var to = Math.Min(file.Count, f.Line + o.EvidenceWindow);
        var window = Squash(string.Join('\n', file.Skip(from).Take(to - from)));
        if (!window.Contains(evidence, StringComparison.Ordinal)) return RejectReason.EvidenceMismatch;
        if (f.Confidence < o.MinConfidence) return RejectReason.LowConfidence;
        if (kept.Any(k => k.Path == f.Path && k.AllCategories.Contains(f.Category, StringComparer.Ordinal) && Math.Abs(k.Line - f.Line) <= 1))
            return RejectReason.Duplicate;
        if (kept.Count >= o.MaxComments) return RejectReason.OverLimit;
        return null;
    }

    internal static string Squash(string s)
    {
        var sb = new StringBuilder(s.Length);
        var space = false;
        foreach (var c in s)
        {
            if (char.IsWhiteSpace(c)) { space = sb.Length > 0; continue; }
            if (space) { sb.Append(' '); space = false; }
            sb.Append(c);
        }
        return sb.ToString();
    }
}
