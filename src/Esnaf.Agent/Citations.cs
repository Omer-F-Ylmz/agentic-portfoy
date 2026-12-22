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

    /// <summary>
    /// The model cites chunk ids inside its sentences, which is what the checks need. A customer reads the sentences without
    /// them and the names of the documents once, at the end.
    /// </summary>
    public static string ForVisitor(string text, Func<string, string?> title, IReadOnlyDictionary<string, string>? plainNames = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(title);
        var names = Extract(text).Select(title).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var plain = Spaces().Replace(Tag().Replace(text, ""), " ");
        plain = LooseEnd().Replace(plain, "$1").Trim();
        foreach (var (name, word) in plainNames ?? new Dictionary<string, string>())
            if (name.Contains('_', StringComparison.Ordinal)) plain = Regex.Replace(plain, $@"[`*]*\b{name}\b(?:\(\))?[`*]*", word, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        return names.Count == 0 ? plain : $"{plain}\n\nKaynak: {string.Join(", ", names)}";
    }

    private static string Fold(string id)
    {
        var sb = new StringBuilder(id.Length);
        foreach (var ch in id.Trim().ToLower(Tr))
            sb.Append(ch switch { 'ç' => 'c', 'ğ' => 'g', 'ı' => 'i', 'ö' => 'o', 'ş' => 's', 'ü' => 'u', ' ' => '-', _ => ch });
        return sb.ToString();
    }

    [GeneratedRegex(@"\[kaynak:\s*([^\]]*)\]", RegexOptions.IgnoreCase)]
    private static partial Regex Tag();

    /// <summary>What a tag leaves behind: a blank before a full stop or at the end of a line, and empty lines.</summary>
    [GeneratedRegex(@"[ \t]+([.,;:!?\n])", RegexOptions.CultureInvariant)]
    private static partial Regex LooseEnd();

    [GeneratedRegex(@"[ \t]{2,}")]
    private static partial Regex Spaces();
}
