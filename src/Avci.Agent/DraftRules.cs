using System.Text.RegularExpressions;
using Avci.Audit;
using Avci.Core;
using Omer.AgentKit;

namespace Avci.Agent;

public enum Channel { Email, WhatsApp }

/// <summary>Who the offer comes from. Lives in a local config file, never in the repository.</summary>
public sealed record SenderProfile(
    string Name,
    string Role,
    string Email,
    string Phone,
    string PortfolioUrl,
    string PriceListUrl,
    IReadOnlyDictionary<string, string>? SectorPortfolio = null)
{
    public const string OptOutLine = "Bu tür mesajlar almak istemiyorsanız \"İSTEMİYORUM\" yazmanız yeterli; listemizden hemen çıkarırım.";

    public string? PortfolioFor(SectorKind sector) =>
        SectorPortfolio is not null && SectorPortfolio.TryGetValue(sector.ToString(), out var url) ? url : null;
}

/// <summary>An offer draft. Never sent by this code: it goes to a human review queue.</summary>
public sealed record Draft(Channel Channel, string Subject, string Body, IReadOnlyList<string> FindingIds, string Source, string? Provider = null);

public sealed record DraftContext(Business Business, AuditReport Report, SenderProfile Sender, IReadOnlyList<string> UntrustedTexts);

/// <summary>
/// The draft filter. It runs in code after every model answer and decides alone whether a draft may reach the review
/// queue; the model's own claims about compliance are never trusted.
/// </summary>
public static partial class DraftRules
{
    public const int EmailMax = 1900;
    public const int WhatsAppMax = 600;
    public const int SubjectMax = 90;

    /// <summary>The message says how many points were found and invites a call; it may name at most this many by topic.</summary>
    public const int MaxNamedTopics = 2;

    /// <summary>Words that make a sentence about a detector's topic. Folded (lower case, Turkish letters stripped).</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Topics = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["https"] = ["https", "ssl", "guvenli baglanti", "guvenlik sertifika", "guvenli degil"],
        ["mobile"] = ["mobil", "telefondan", "telefonda duzgun", "ekran boyut"],
        ["seo-basics"] = ["seo", "arama motor", "google'da", "googleda", "aramalarda", "meta aciklama"],
        ["local-schema"] = ["yapisal veri", "schema", "zengin sonuc"],
        ["analytics"] = ["analitik", "analytics", "olcum", "ziyaretci istatistik", "ziyaretci sayi", "piksel", "pixel"],
        ["booking"] = ["randevu", "rezervasyon", "online siparis", "siparis al"],
        ["contact"] = ["iletisim bilgi", "iletisim formu", "ulasilamiyor", "ulasmak zor"],
        ["whatsapp"] = ["whatsapp"],
        ["social"] = ["instagram", "facebook", "sosyal medya", "tiktok"],
        ["menu-catalog"] = ["menu", "katalog", "urun listesi"],
        ["ecommerce"] = ["e-ticaret", "eticaret", "online satis", "internetten satis", "sepet", "odeme sayfa"],
        ["performance"] = ["hizi ", "hizli", "hizlan", "yavas", "performans", "gec aciliyor", "agir sayfa", "agir acil"],
        ["freshness"] = ["guncel degil", "guncellenmemis", "eski gorun", "telif yili"],
    };

    /// <summary>Price, pressure, invented numbers and personal forms of address. Regexes over folded text.</summary>
    private static readonly string[] Forbidden =
    [
        "fiyat", "ucret", @"tl\b", "lira", "indirim", "kampanya", "garanti", @"hemen\b", "acil", "son firsat", "kacirma", "sinirli",
        "bedava", "rakip", "kaybed", "musteri kaybi", @"kayip\b", "yuzde", "kat daha", @"en iyi\b", "numara bir",
        @"bey\b", @"hanim\b", @"sayin\b", "kesin sonuc",
    ];

    /// <summary>
    /// Parts of a site a sentence can call broken in words that <see cref="Topics"/> does not list ("telefonlarda düzgün
    /// görünmüyor"). With the detectors that could prove it; none means nothing we measure proves it.
    /// </summary>
    private static readonly (string Word, string[] Detectors)[] Subjects =
    [
        ("telefon", ["mobile", "contact"]), ("cep ", ["mobile"]), ("tablet", ["mobile"]), ("ekran", ["mobile"]), ("responsive", ["mobile"]),
        ("iletisim", ["contact"]), ("ulas", ["contact"]), ("harita", []), ("adres", ["contact"]), ("ziyaretci", ["analytics"]), ("takib", ["analytics"]), ("takip", ["analytics"]),
        ("sosyal", ["social"]), ("hesap", ["social"]), ("hesab", ["social"]), ("yuklen", ["performance"]), ("acilis", ["performance"]), ("arama", ["seo-basics"]), ("google", ["seo-basics"]),
        ("guvenli", ["https"]), ("form", ["contact", "booking"]), ("gorsel", []), ("resim", []), ("fotograf", []), ("yazi", []), ("icerik", ["freshness"]),
        ("dil ", []), ("yorum", []), ("video", []), ("buton", []), ("dugme", []), ("tasarim", []), ("logo", []), ("urun", ["menu-catalog", "ecommerce"]), ("satis", ["ecommerce"]),
    ];

    private static string? UnprovenSubject(string sentence, HashSet<string> bound)
    {
        foreach (var (word, detectors) in Subjects)
            if (ContainsWord(sentence, word) && !detectors.Any(bound.Contains)) return word.Trim();
        return null;
    }

    private static readonly string[] Openings = ["merhaba", "iyi gunler"];

    public static IReadOnlyList<string> Check(Draft draft, DraftContext ctx)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(ctx);
        var v = new List<string>();
        var sender = ctx.Sender;
        var body = draft.Body ?? "";
        var subject = draft.Subject ?? "";
        var text = subject + "\n" + body;

        if (draft.Channel == Channel.Email)
        {
            if (subject.Trim().Length == 0) v.Add("e-postada konu zorunlu");
            if (subject.Length > SubjectMax) v.Add($"konu {SubjectMax} karakteri geçiyor");
            if (body.Length > EmailMax) v.Add($"e-posta {EmailMax} karakteri geçiyor ({body.Length})");
        }
        else
        {
            if (subject.Length > 0) v.Add("WhatsApp taslağında konu olmaz");
            if (body.Length > WhatsAppMax) v.Add($"WhatsApp {WhatsAppMax} karakteri geçiyor ({body.Length})");
        }

        if (HasHiddenOrForeignLetters(text)) v.Add("görünmez karakter, Latin olmayan harf ya da taklit işaret var");
        if (!body.Contains(sender.Name, StringComparison.Ordinal)) v.Add("gönderen adı yok");
        if (!body.Contains(SenderProfile.OptOutLine, StringComparison.Ordinal)) v.Add("ret satırı yok ya da değiştirilmiş");
        var portfolio = sender.PortfolioFor(Sectors.Classify(ctx.Business.Sector)) ?? sender.PortfolioUrl;
        if (!body.Contains(portfolio, StringComparison.Ordinal)) v.Add("portföy bağlantısı yok");

        var ids = draft.FindingIds ?? [];
        if (ids.Count == 0) v.Add("en az bir bulguya bağlanmalı");
        if (ids.Distinct(StringComparer.Ordinal).Count() != ids.Count) v.Add("aynı bulgu iki kez bağlanmış");
        foreach (var id in ids)
        {
            var f = ctx.Report.Get(id);
            if (f is null) v.Add($"'{id}' diye bir bulgu yok");
            else if (!f.IsClaimable || f.Presence != Presence.Absent) v.Add($"'{id}' kanıtlı bir eksik değil ({f.Presence})");
        }

        var folded = Sectors.Fold(StripAllowed(text, ctx, portfolio));
        var bound = ids.ToHashSet(StringComparer.Ordinal);
        var named = 0;
        foreach (var (detector, words) in Topics)
        {
            var hit = words.FirstOrDefault(w => ContainsWord(folded, w));
            if (hit is null) continue;
            named++;
            if (!bound.Contains(detector)) v.Add($"bağsız iddia: \"{hit}\" ({detector}) kanıtlı bir eksiğe bağlı değil");
        }
        foreach (var sentence in Sentences(folded))
            if (Defect().IsMatch(sentence) && UnprovenSubject(sentence, bound) is { } part)
                v.Add($"bağsız iddia: \"{part}\" için eksik ya da bozuk deniyor ama bağlı bir bulgu bunu söylemiyor");
        if (named > MaxNamedTopics) v.Add($"eksikler tek tek sayılmaz: {named} konu adıyla anılmış, en çok {MaxNamedTopics}");
        foreach (var w in Forbidden)
            if (Regex.Match(folded, @"(?<![\p{L}\p{N}])" + w, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200)) is { Success: true } m)
                v.Add($"yasak ifade: \"{m.Value}\"");

        var count = CountClaim().Match(folded);
        if (count.Success && NumberWord(count.Groups[1].Value) is { } n && n != ids.Count) v.Add($"metin {n} nokta diyor, bağlı bulgu {ids.Count}");
        var digits = Digits().Matches(count.Success ? folded.Remove(count.Index, count.Length) : folded);
        if (digits.Count > 0) v.Add("izin verilmeyen sayı: " + digits[0].Value);

        var bodyFolded = Sectors.Fold(body);
        if (!Openings.Any(o => bodyFolded.StartsWith(o, StringComparison.Ordinal))) v.Add("\"Merhaba\" ya da \"İyi günler\" ile başlamalı");
        var firstTwo = string.Join(" ", Sentences(Sectors.Fold(body)).Take(2));
        if (Topics.Values.SelectMany(w => w).Any(w => ContainsWord(firstTwo, w))) v.Add("önce tanıtım: ilk iki cümlede eksik konusu olmamalı");

        if (SpelledAddress().Match(folded) is { Success: true } spelled) v.Add("yazıyla verilmiş adres: " + spelled.Value.Trim());
        foreach (Match e in Email().Matches(text))
            if (!string.Equals(e.Value, sender.Email, StringComparison.OrdinalIgnoreCase)) v.Add("izin verilmeyen e-posta: " + e.Value);
        var noEmail = Email().Replace(text, " ");
        foreach (Match u in Url().Matches(noEmail))
            if (!AllowedUrls(ctx, portfolio).Any(a => SameUrl(a, u.Value))) v.Add("izin verilmeyen bağlantı: " + u.Value);
        foreach (Match p in Phone().Matches(Url().Replace(noEmail, " ")))
            if (DigitsOf(p.Value) != DigitsOf(sender.Phone)) v.Add("izin verilmeyen telefon: " + p.Value);

        foreach (var signal in Untrusted.DetectInjectionSignals(text)) v.Add("enjeksiyon izi: " + signal);
        if (CopiedFrom(text, ctx.UntrustedTexts, SafeName(ctx.Business.Name) ? ctx.Business.Name : "") is { } copied) v.Add("site içeriğinden kopyalanmış metin: \"" + copied + "\"");
        if (ctx.Business.Name.Length > 0 && !SafeName(ctx.Business.Name) && body.Contains(ctx.Business.Name, StringComparison.Ordinal))
            v.Add("güvenli olmayan işletme adı metne konmuş");
        return v;
    }

    /// <summary>A business name is used in text only when it is short plain text with no link, address, digits or instruction.</summary>
    public static bool SafeName(string name) =>
        name.Length is > 1 and <= 60 && !HasHiddenOrForeignLetters(name) && !name.Any(char.IsControl) && !name.Contains('@', StringComparison.Ordinal) && !Url().IsMatch(name) && !name.Any(char.IsDigit)
        && !name.Contains('<', StringComparison.Ordinal) && Untrusted.DetectInjectionSignals(name).Count == 0
        && !Topics.Values.SelectMany(w => w).Any(w => ContainsWord(Sectors.Fold(name), w))
        && !Forbidden.Any(w => Regex.IsMatch(Sectors.Fold(name), @"(?<![\p{L}\p{N}])" + w, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200)));

    /// <summary>"fi[zero width space]yat" or a Cyrillic "а" reads like a normal word to a person and slips past every rule below.</summary>
    private static bool HasHiddenOrForeignLetters(string text)
    {
        foreach (var r in text.EnumerateRunes())
        {
            var c = System.Text.Rune.GetUnicodeCategory(r);
            if (c is System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.PrivateUse or System.Globalization.UnicodeCategory.OtherNotAssigned) return true;
            if (c == System.Globalization.UnicodeCategory.Control && r.Value is not ('\n' or '\r' or '\t')) return true;
            if (System.Text.Rune.IsLetter(r) && r.Value > 0x24F) return true;
            if (r.Value > 0x7F && (r.Value is 0x3002 or 0xFF61 || c is System.Globalization.UnicodeCategory.OtherNumber or System.Globalization.UnicodeCategory.LetterNumber or System.Globalization.UnicodeCategory.DecimalDigitNumber)) return true;
            if (r.Value is >= 0xFE50 and <= 0xFE6F or >= 0xFF00 and <= 0xFFEF or 0x2024 or 0x2025) return true;
        }
        return false;
    }

    private static IEnumerable<string> AllowedUrls(DraftContext ctx, string portfolio)
    {
        yield return portfolio;
        yield return ctx.Sender.PortfolioUrl;
        yield return ctx.Sender.PriceListUrl;
        if (ctx.Business.Website is { } w) yield return w;
    }

    private static bool SameUrl(string allowed, string found)
    {
        static string N(string s) => s.Trim().TrimEnd('.', ',', ')', '/').Replace("https://", "", StringComparison.OrdinalIgnoreCase).Replace("http://", "", StringComparison.OrdinalIgnoreCase).Replace("www.", "", StringComparison.OrdinalIgnoreCase).ToLowerInvariant();
        return N(allowed) == N(found);
    }

    private static string StripAllowed(string text, DraftContext ctx, string portfolio)
    {
        var s = text;
        foreach (var a in AllowedUrls(ctx, portfolio).Where(a => a.Length > 0).OrderByDescending(a => a.Length)) s = s.Replace(a, " ", StringComparison.OrdinalIgnoreCase);
        s = s.Replace(ctx.Sender.Email, " ", StringComparison.OrdinalIgnoreCase).Replace(ctx.Sender.Phone, " ", StringComparison.Ordinal);
        s = s.Replace(SenderProfile.OptOutLine, " ", StringComparison.Ordinal).Replace(ctx.Sender.Name, " ", StringComparison.Ordinal);
        if (SafeName(ctx.Business.Name)) s = s.Replace(ctx.Business.Name, " ", StringComparison.Ordinal);
        return s;
    }

    private static bool ContainsWord(string folded, string word) =>
        Regex.IsMatch(folded, @"(?<![\p{L}\p{N}])" + Regex.Escape(word), RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    private static int? NumberWord(string s) => s switch
    {
        "bir" => 1, "iki" => 2, "uc" => 3, "dort" => 4, "bes" => 5, "alti" => 6, "yedi" => 7, "sekiz" => 8, "dokuz" => 9, "on" => 10,
        _ => int.TryParse(s, out var n) ? n : null,
    };

    private static IEnumerable<string> Sentences(string text) => SentenceSplit().Split(text).Where(s => s.Trim().Length > 0);

    private static string DigitsOf(string s) => new string(s.Where(char.IsDigit).ToArray()).TrimStart('9', '0');

    /// <summary>First run of six words that appears both in the draft and in content taken from the business's site. A long business name is not a copy.</summary>
    private static string? CopiedFrom(string text, IReadOnlyList<string> untrusted, string name)
    {
        var draftWords = Words(Sectors.Fold(text));
        if (draftWords.Count < 6 || untrusted.Count == 0) return null;
        var shingles = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i + 6 <= draftWords.Count; i++) shingles.Add(string.Join(' ', draftWords.Skip(i).Take(6)));
        var own = Words(Sectors.Fold(name));
        for (var i = 0; i + 6 <= own.Count; i++) shingles.Remove(string.Join(' ', own.Skip(i).Take(6)));
        foreach (var u in untrusted)
        {
            var w = Words(Sectors.Fold(u));
            for (var i = 0; i + 6 <= w.Count; i++)
            {
                var s = string.Join(' ', w.Skip(i).Take(6));
                if (shingles.Contains(s)) return s;
            }
        }
        return null;
    }

    private static List<string> Words(string s) => [.. WordRx().Matches(s).Select(m => m.Value)];

    [GeneratedRegex(@"\b(\d+|bir|iki|uc|dort|bes|alti|yedi|sekiz|dokuz|on) (?:farkli )?(?:nokta|konu|alan)", RegexOptions.CultureInvariant)]
    private static partial Regex CountClaim();

    [GeneratedRegex(@"\byok(?:tur)?\b|\bdegil(?:dir)?\b|gorunmuyor|bulunmuyor|calismiyor|acilmiyor|yuklenmiyor|cikmiyor|yer almiyor|\beksik|\bbozuk|\bkirik|\bhatali|\byavas|\bzor\b|\bgec (?:acil|yuklen)|\bbulamadim|\bgoremedim|\bsorun|\bproblem", RegexOptions.CultureInvariant)]
    private static partial Regex Defect();

    /// <summary>"evil[.]com", "ad (at) firma (dot) com", "firma nokta com": readable for a person, invisible to the link rules.</summary>
    [GeneratedRegex(@"[\[({]\s?(?:at|dot|nokta|kuyruklu a|\.|@)\s?[\])}]|\b(?:nokta|dot)\s+(?:com|net|org|tr|info|co|io)\b|\b(?:com|net|org|info)\s+(?:nokta|dot)\b", RegexOptions.CultureInvariant)]
    private static partial Regex SpelledAddress();

    [GeneratedRegex(@"\d", RegexOptions.CultureInvariant)]
    private static partial Regex Digits();

    [GeneratedRegex(@"(?:https?://|www\.)[^\s<>""')]+|\b[a-z0-9-]+(?:\.[a-z0-9-]+)*\.[a-z]{2,}\b(?:/[^\s<>""')]*)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Url();

    [GeneratedRegex(@"[\w.+-]+@[\w-]+(?:\.[\w-]+)+", RegexOptions.CultureInvariant)]
    private static partial Regex Email();

    [GeneratedRegex(@"\+?\d[\d\s().-]{8,}\d", RegexOptions.CultureInvariant)]
    private static partial Regex Phone();

    [GeneratedRegex(@"(?<=[.!?])\s+|\n+", RegexOptions.CultureInvariant)]
    private static partial Regex SentenceSplit();

    [GeneratedRegex(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex WordRx();
}
