using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Esnaf.Agent;

public static partial class Citations
{
    private static readonly CultureInfo Tr = new("tr-TR");

    public static string Fix(string text, IReadOnlySet<string> known)
    {
        var folded = known.GroupBy(Fold).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var fixedText = Tag().Replace(text, m =>
        {
            var ids = m.Groups[1].Value.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(id => known.Contains(id) ? id : folded.GetValueOrDefault(Fold(id)))
                .Where(id => id is not null)
                .Distinct()
                .ToList();
            return ids.Count == 0 ? "" : $"[kaynak: {string.Join(", ", ids)}]";
        });
        return Spaces().Replace(fixedText, " ").Replace(" .", ".", StringComparison.Ordinal).Trim();
    }

    public static IReadOnlyList<string> Extract(string text) =>
        Tag().Matches(text).SelectMany(m => m.Groups[1].Value.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)).ToList();

    private static string Fold(string id)
    {
        var sb = new StringBuilder(id.Length);
        foreach (var ch in id.Trim().ToLower(Tr))
            sb.Append(ch switch { 'ç' => 'c', 'ğ' => 'g', 'ı' => 'i', 'ö' => 'o', 'ş' => 's', 'ü' => 'u', ' ' => '-', _ => ch });
        return sb.ToString();
    }

    [GeneratedRegex(@"\[kaynak:\s*([^\]]*)\]", RegexOptions.IgnoreCase)]
    private static partial Regex Tag();

    [GeneratedRegex(@"[ \t]{2,}")]
    private static partial Regex Spaces();
}
