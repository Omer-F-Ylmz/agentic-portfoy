using System.Globalization;
using System.Text.RegularExpressions;

namespace Omer.AgentKit;

public static partial class TrNumber
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public static bool TryParse(string? text, out decimal value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var s = Noise().Replace(text.Trim(), "");
        if (s.Length == 0) return false;

        if (s.Contains(','))
            return decimal.TryParse(s, NumberStyles.Number, Tr, out value);

        if (ThousandsOnly().IsMatch(s))
            return decimal.TryParse(s.Replace(".", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out value);

        return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
    }

    public static decimal Parse(string text) =>
        TryParse(text, out var v) ? v : throw new FormatException("Sayı okunamadı. Örnek: 12.500 veya 12.500,75");

    public static string Format(decimal value) => value.ToString("N2", Tr);

    [GeneratedRegex(@"[\s₺%]|TL$|tl$", RegexOptions.CultureInvariant)]
    private static partial Regex Noise();

    /// <summary>"12.500" is twelve thousand five hundred, but "0.500" can only be a half.</summary>
    [GeneratedRegex(@"^-?[1-9]\d{0,2}(\.\d{3})+$", RegexOptions.CultureInvariant)]
    private static partial Regex ThousandsOnly();
}
