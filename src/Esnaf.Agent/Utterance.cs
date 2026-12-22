using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Esnaf.Core;

namespace Esnaf.Agent;

/// <summary>What one message of a customer says, as far as it can be read without a language model.</summary>
public sealed partial record Utterance(string Text, string Folded, DateOnly? Day, TimeOnly? At, TimeOnly? After, TimeOnly? Before, string? Name, string? Phone, string? Code)
{
    public bool HasWhen => Day is not null || At is not null || After is not null || Before is not null;

    private static readonly CultureInfo Tr = new("tr-TR");
    private static readonly string[] Months = ["ocak", "subat", "mart", "nisan", "mayis", "haziran", "temmuz", "agustos", "eylul", "ekim", "kasim", "aralik"];
    private static readonly (string Word, DayOfWeek Day)[] Weekdays =
    [
        ("pazartesi", DayOfWeek.Monday), ("sali", DayOfWeek.Tuesday), ("carsamba", DayOfWeek.Wednesday), ("persembe", DayOfWeek.Thursday),
        ("cumartesi", DayOfWeek.Saturday), ("cuma", DayOfWeek.Friday), ("pazar", DayOfWeek.Sunday),
    ];

    /// <param name="today">Today in the salon.</param>
    /// <param name="nameExpected">The assistant has just asked for a name, so two bare words are one.</param>
    /// <param name="closing">The day is nearly over: "salı", said on a Tuesday evening, is next week's.</param>
    public static Utterance Read(string text, DateOnly today, bool nameExpected = false, bool closing = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        text = Pictures().Replace(text, "");
        var f = Expand(Fold(text));
        // A code and a phone in one message are both digits; the zero in front tells them apart.
        var written = PhoneWithZero().IsMatch(text) ? PhoneWithZero() : BarePhone();
        var phone = written.Matches(text).Select(m => TrPhone.TryNormalize(m.Value, out var p) ? p : null).FirstOrDefault(p => p is not null);
        var rest = written.Replace(f, " ");
        var code = CodeLike().Match(rest) is { Success: true } c ? c.Value : null;
        var day = ReadDay(rest, today, closing);
        var (at, after, before) = ReadTime(DayAndMonth().Replace(rest, " "));
        return new Utterance(text, f, day, at, after, before, ReadName(text, nameExpected), phone, code);
    }

    private static DateOnly? ReadDay(string f, DateOnly today, bool closing)
    {
        if (DayAndMonth().Match(f) is { Success: true } d)
        {
            var month = d.Groups["ay"].Success ? Array.IndexOf(Months, d.Groups["ay"].Value) + 1 : int.Parse(d.Groups["no"].Value, CultureInfo.InvariantCulture);
            var number = int.Parse(d.Groups["gun"].Value, CultureInfo.InvariantCulture);
            if (month is >= 1 and <= 12 && number >= 1 && number <= DateTime.DaysInMonth(today.Year, month))
            {
                var date = new DateOnly(today.Year, month, number);
                return date < today ? date.AddYears(1) : date;
            }
        }
        // "Geçen salı gelmiştim" names a day nobody can book, and "iki ay sonra" names none at all.
        f = PastDay().Replace(f, " ");
        if (FarAhead().IsMatch(f)) return null;
        if (InDays().Match(f) is { Success: true } n) return today.AddDays(int.Parse(n.Groups[1].Value, CultureInfo.InvariantCulture));
        if (Regex.IsMatch(f, @"\b(?:haftaya|gelecek hafta|onumuzdeki hafta) bugun")) return today.AddDays(7);
        if (Regex.IsMatch(f, @"\bobur gun|\bertesi gun|\byarindan sonra")) return today.AddDays(2);
        if (Regex.IsMatch(f, @"\byarin")) return today.AddDays(1);
        if (Regex.IsMatch(f, @"\bbugun|\bsimdi|\bhemen|\bbu (?:gun|sabah|ogle|aksam|gece)")) return today;
        if (Regex.IsMatch(f, @"\bhafta ?sonu") && !Regex.IsMatch(f, @"\bpazar(?!tesi)")) return today.AddDays(((int)DayOfWeek.Saturday - (int)today.DayOfWeek + 7) % 7);
        // "Perşembe olmaz, cuma olsun": the day named last is the one that is wanted.
        var named = Weekdays.Select(w => (w.Day, At: Regex.Matches(f, $@"\b{w.Word}(?:ye|ya|yi|si|leri|den|dan|gunu|\b)").LastOrDefault()?.Index ?? -1)).Where(w => w.At >= 0).OrderBy(w => w.At).ToList();
        if (named.Count == 0) return Regex.IsMatch(f, @"\baksama\b") ? today : null;
        var wanted = named[^1].Day;
        if (Regex.IsMatch(f, @"\b(?:haftaya|gelecek hafta|onumuzdeki hafta|seneye)\b"))
            return today.AddDays(7 - ((int)today.DayOfWeek + 6) % 7 + ((int)wanted + 6) % 7);
        var ahead = ((int)wanted - (int)today.DayOfWeek + 7) % 7;
        return today.AddDays(ahead == 0 && closing ? 7 : ahead);
    }

    private static (TimeOnly?, TimeOnly?, TimeOnly?) ReadTime(string f)
    {
        if (Clock().Match(f) is { Success: true } c && Hour(c.Groups[1].Value, c.Groups[2].Value) is { } exact) return (exact, null, null);
        if (Spoken().Match(f) is { Success: true } s && Hour(s.Groups[1].Success ? s.Groups[1].Value : s.Groups[2].Value, s.Groups["bucuk"].Success || s.Value.Contains("bucuk", StringComparison.Ordinal) ? "30" : "00") is { } said) return (said, null, null);
        if (Regex.IsMatch(f, @"\b(?:aksamustu|aksam ustu|aksam|is cikisi|isten sonra|gec saat)")) return (null, new TimeOnly(17, 0), null);
        if (Regex.IsMatch(f, @"\bogleden sonra|\bikindi")) return (null, new TimeOnly(13, 0), null);
        if (Regex.IsMatch(f, @"\bogleden once|\bsabah|\berken saat")) return (null, null, new TimeOnly(12, 0));
        if (Regex.IsMatch(f, @"\bogle(?:n|yin| arasi|ye dogru)?\b")) return (null, new TimeOnly(11, 30), new TimeOnly(15, 0));
        return (null, null, null);
    }

    /// <summary>Nobody has a haircut at three in the morning, so a small number is an afternoon hour.</summary>
    private static TimeOnly? Hour(string hour, string minute)
    {
        var (h, m) = (int.Parse(hour, CultureInfo.InvariantCulture), int.Parse(minute, CultureInfo.InvariantCulture));
        if (h is >= 1 and <= 7) h += 12;
        return h is >= 0 and <= 23 && m is >= 0 and <= 59 ? new TimeOnly(h, m) : null;
    }

    private static string? ReadName(string text, bool expected)
    {
        if (Introduced().Match(text) is { Success: true } i && Tidy(i.Groups[1].Value) is { } said) return said;
        if (BeforePhone().Match(text.Trim()) is { Success: true } b && Tidy(b.Groups[1].Value) is { } before) return before;
        var words = text.Trim(' ', '.', ',', '!').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return expected && words.Length is >= 2 and <= 4 && words.All(w => w.All(ch => char.IsLetter(ch) || ch is '\'' or '-')) && !NotAName().IsMatch(Fold(text)) && !Speech().IsMatch(Fold(text)) ? Tidy(text) : null;
    }

    private static string? Tidy(string name)
    {
        var words = name.Split([' ', ',', '.', ':'], StringSplitOptions.RemoveEmptyEntries).Where(w => !NotAName().IsMatch(Fold(w))).Take(4).ToList();
        return words.Count == 0 ? null : string.Join(' ', words.Select(w => char.ToUpper(w[0], Tr) + w[1..].ToLower(Tr)));
    }

    /// <summary>Lower case without Turkish accents, so that a customer without a Turkish keyboard is understood as well.</summary>
    public static string Fold(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text.ToLower(Tr))
            sb.Append(ch switch { 'ç' => 'c', 'ğ' => 'g', 'ı' => 'i', 'ö' => 'o', 'ş' => 's', 'ü' => 'u', 'â' => 'a', 'î' => 'i', 'û' => 'u', '’' => '\'', _ => ch });
        return sb.ToString();
    }

    /// <summary>What people shorten when they type with a thumb.</summary>
    private static string Expand(string f) => Short().Replace(f, m => m.Value switch
    {
        "rdv" or "rndv" or "rnd" => "randevu",
        "pzt" or "pts" => "pazartesi",
        "sal" => "sali",
        "crs" or "car" => "carsamba",
        "prs" or "per" => "persembe",
        "cum" => "cuma",
        "cmt" or "cts" => "cumartesi",
        "paz" => "pazar",
        "yrn" => "yarin",
        "bgn" => "bugun",
        "tel" => "telefon",
        _ => "selam",
    });

    [GeneratedRegex(@"\b(?:rdv|rndv|rnd|pzt|pts|sal|crs|car|prs|per|cum|cmt|cts|paz|yrn|bgn|tel|slm)\b", RegexOptions.CultureInvariant)]
    private static partial Regex Short();

    [GeneratedRegex(@"[\p{So}\p{Cs}\p{Sk}\uFE0F\u200D]+", RegexOptions.CultureInvariant)]
    private static partial Regex Pictures();

    [GeneratedRegex(@"(?<!\d)(?:\+?90|\(?0)[\s\-.()]*[2-58]\d{2}[\s\-.)]*\d{3}[\s\-.]*\d{2}[\s\-.]*\d{2}(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex PhoneWithZero();

    [GeneratedRegex(@"(?<!\d)\(?5\d{2}[\s\-.)]*\d{3}[\s\-.]*\d{2}[\s\-.]*\d{2}(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex BarePhone();

    [GeneratedRegex(@"(?<![\d.,:])\d{6}(?![\d.,:]\d|\d)", RegexOptions.CultureInvariant)]
    private static partial Regex CodeLike();

    [GeneratedRegex(@"\b(?<gun>\d{1,2})\s*(?<ay>ocak|subat|mart|nisan|mayis|haziran|temmuz|agustos|eylul|ekim|kasim|aralik)|\b(?<gun>[0-2]?\d|3[01])[./](?<no>0?[1-9]|1[0-2])\b(?:[./]\d{2,4})?", RegexOptions.CultureInvariant)]
    private static partial Regex DayAndMonth();

    [GeneratedRegex(@"\b(\d{1,2}) gun sonra", RegexOptions.CultureInvariant)]
    private static partial Regex InDays();

    [GeneratedRegex(@"(?<![\d.,])([01]?\d|2[0-3])[:.]([0-5]\d)(?!\d|\s*(?:tl|lira|₺))", RegexOptions.CultureInvariant)]
    private static partial Regex Clock();

    [GeneratedRegex(@"\bsaat (\d{1,2})(?<bucuk> bucuk)?\b|\b(\d{1,2})(?: bucuk)?(?: ?(?:gibi|civari|sularinda|uygun|olsun|olur|iyi)\b|'?(?:de|da|te|ta|e|a|ye|ya|yi|i|u)\b| bucuk\b)(?! (?:tl|lira|gun|kisi|yas))", RegexOptions.CultureInvariant)]
    private static partial Regex Spoken();

    [GeneratedRegex(@"(?:[Aa]d[ıi]m|[İIiı]smim|[Bb]en|[Aa]d soyad:?|[İIiı]sim:?)\s+((?:\p{Lu}[\p{L}'-]+)(?:\s+\p{Lu}[\p{L}'-]+){0,3})", RegexOptions.CultureInvariant)]
    private static partial Regex Introduced();

    [GeneratedRegex(@"^(?:.*[.,:;]\s*)?((?:[\p{L}'-]{2,}\s+){0,3}[\p{L}'-]{2,})[\s,.:;-]*(?:(?:telefon\w*|tel|numara\w*|no)[\s:.]*)?(?=\+?\(?(?:90|0)?[\s(]*5\d{2})", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex BeforePhone();

    [GeneratedRegex(@"^(?:adim|ismim|ben|adi|isim|telefon\w*|tel|numara\w*|no|ve|merhaba|selam|evet|hayir|tamam|olur|bugun|yarin|sabah|aksam|ogle\w*|sonra|once|saat|gun\w*|pazartesi|sali|carsamba|persembe|cuma|cumartesi|pazar|sac|sakal|kesim\w*|boya\w*|fon|erkek|kadin|randevu\w*|lutfen|istiyorum|olsun|gibi|bilmiyorum|kodu\w*|yok|icin)\b", RegexOptions.CultureInvariant)]
    private static partial Regex NotAName();

    /// <summary>
    /// The assistant asked for a name and got something else: "park yeri var mı", "gerek yok", "teşekkür ederim". Only whole
    /// words that are no Turkish names stand here, because Mine, Kartal and Yasin are.
    /// </summary>
    [GeneratedRegex(@"\b(?:ne|nedir|neler|nasil|neden|niye|nerede|kac|kaca|kacta|kim|hangi|hangisi|m[iu](?:y[iu][mz]|s[iu]n(?:[iu]z)?|d[iu]r)?|var|yok|degil|gerek|gerekmez|kalsin|bosver\w*|bos ver\w*|fark etmez|farketmez|onemli|onemsiz|tesekkur\w*|sag ?ol\w*|eyvallah|cok|pahali|ucuz|baska|bir|sey|soru|sorum|iptal|fiyat\w*|kampanya\w*|indirim\w*|park|otopark|kart|karti|kartla|nakit|taksit|adres\w*|acik|kapali|salon\w*|vermek|vermem|istemem|istemiyorum|sonra|simdi|once|olmaz|peki|\w{2,}(?:iyor|uyor|iyorum|uyorum|ecegim|acagim))\b", RegexOptions.CultureInvariant)]
    private static partial Regex Speech();

    [GeneratedRegex(@"\bgecen (?:hafta |ay )?(?:pazartesi|sali|carsamba|persembe|cumartesi|cuma|pazar)\w*|\bgecen (?:hafta|ay|yil|sene|gun)\w*", RegexOptions.CultureInvariant)]
    private static partial Regex PastDay();

    [GeneratedRegex(@"\b(?:\d+|bir|iki|uc|dort|bes|alti) (?:ay|yil|sene) sonra", RegexOptions.CultureInvariant)]
    private static partial Regex FarAhead();
}
