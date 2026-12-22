using System.Globalization;
using System.Text.RegularExpressions;

namespace Omer.AgentKit;

/// <summary>
/// Reads a number the way people in Turkey write one, and refuses it when it can be read in two ways: "81,210" is eighty-one
/// lira to one person and eighty-one thousand to another, and a wrong guess is wrong by a factor of a thousand.
/// </summary>
public static partial class TrNumber
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public static bool TryParse(string? text, out decimal value)
    {
        value = 0;
        var s = Strip(text);
        if (s.Length == 0 || Ambiguous().IsMatch(s)) return false;

        string digits;
        if (Grouped().Match(s) is { Success: true } g) digits = Join(g, new string(g.Groups["whole"].Value.Where(char.IsAsciiDigit).ToArray()));
        else if (Plain().Match(s) is { Success: true } p) digits = Join(p, p.Groups["whole"].Value);
        else return false;
        return decimal.TryParse(digits, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
    }

    public static decimal Parse(string text) => TryParse(text, out var v) ? v : throw new FormatException(Problem(text));

    public static bool IsAmbiguous(string? text) => Ambiguous().IsMatch(Strip(text));

    /// <summary>What to tell someone whose number was refused.</summary>
    public static string Problem(string? text)
    {
        var s = Strip(text);
        return IsAmbiguous(text)
            ? $"\"{s}\" iki türlü okunabiliyor: {s.Replace(',', '.')} mi, {s.TrimEnd('0').TrimEnd(',')} mi? Binlikleri noktayla, kuruşu virgülle yazın. Örnek: 12.500 veya 12.500,75"
            : "Sayı okunamadı. Örnek: 12.500 veya 12.500,75";
    }

    public static string Format(decimal value) => value.ToString("N2", Tr);

    /// <summary>Takes the currency, the percent sign and the "no kuruş" dash of "1.250,-" away.</summary>
    private static string Strip(string? text) =>
        text is null ? "" : NoCents().Replace(After().Replace(Before().Replace(text, ""), ""), "").Trim();

    private static string Join(Match m, string whole) =>
        (m.Groups["minus"].Success ? "-" : "") + whole + (m.Groups["part"] is { Success: true, Value: var part } ? "." + part : "");

    [GeneratedRegex(@"^\s*(?:(?:₺|%|TL|TRY|y[uü]zde)\s*)+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, 1000)]
    private static partial Regex Before();

    [GeneratedRegex(@"(?:\s*(?:₺|%|TL|TRY|(?:t[uü]rk\s+)?l[iıİ]ra(?:s[iıİ])?))+\s*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, 1000)]
    private static partial Regex After();

    [GeneratedRegex(@"(?<=[0-9])[.,]\s*[-–—]\s*$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex NoCents();

    /// <summary>One comma with three digits behind it. "0,125" and "1234,567" can only be fractions.</summary>
    [GeneratedRegex(@"^[-−+]?\s*[1-9][0-9]{0,2},[0-9]{3}$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Ambiguous();

    /// <summary>1.250.000,75 and 1 250 000,75 and 1'250'000,75; also 1,250,000.75, where the point settles what the commas are.</summary>
    [GeneratedRegex(@"^(?:(?<minus>[-−])|\+)?\s*(?:(?<whole>[1-9][0-9]{0,2}(?:\.[0-9]{3})+)(?:,(?<part>[0-9]+))?|(?<whole>[1-9][0-9]{0,2}(?<sep>[ '’\u00A0\u202F])[0-9]{3}(?:\k<sep>[0-9]{3})*)(?:[.,](?<part>[0-9]+))?|(?<whole>[1-9][0-9]{0,2}(?:,[0-9]{3})+)\.(?<part>[0-9]+)|(?<whole>[1-9][0-9]{0,2}(?:,[0-9]{3}){2,}))$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Grouped();

    /// <summary>12500, 12,5 and 12500.5. "12.500" never comes here: it is a grouped number.</summary>
    [GeneratedRegex(@"^(?:(?<minus>[-−])|\+)?\s*(?<whole>[0-9]+)(?:[.,](?<part>[0-9]+))?$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Plain();
}
