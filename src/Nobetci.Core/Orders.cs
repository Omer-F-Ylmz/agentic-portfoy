using System.Text.RegularExpressions;

namespace Nobetci.Core;

public static class OrderFlow
{
    private static readonly Dictionary<OrderState, OrderState[]> Allowed = new()
    {
        [OrderState.Open] = [OrderState.Assigned, OrderState.InProgress, OrderState.Cancelled],
        [OrderState.Assigned] = [OrderState.InProgress, OrderState.Open, OrderState.Cancelled],
        [OrderState.InProgress] = [OrderState.Done, OrderState.Assigned, OrderState.Cancelled],
        [OrderState.Done] = [OrderState.Verified, OrderState.InProgress],
        [OrderState.Verified] = [],
        [OrderState.Cancelled] = [OrderState.Open],
    };

    public static bool Can(OrderState from, OrderState to) => Allowed[from].Contains(to);

    public static IReadOnlyList<OrderState> Next(OrderState from) => Allowed[from];

    public static bool IsActive(OrderState s) => s is OrderState.Open or OrderState.Assigned or OrderState.InProgress;
}

public static class Deadlines
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "Turkey Standard Time" : "Europe/Istanbul");
    private static readonly TimeSpan EndOfDay = TimeSpan.FromHours(18);

    public static DateTimeOffset ToLocal(DateTimeOffset utc) => TimeZoneInfo.ConvertTime(utc, Zone);

    public static DateOnly LocalDate(DateTimeOffset utc) => DateOnly.FromDateTime(ToLocal(utc).DateTime);

    /// <summary>Emergencies run on the clock; everything else ends at 18:00 of a working day.</summary>
    public static (DateTimeOffset Assign, DateTimeOffset Complete) For(Priority priority, DateTimeOffset nowUtc) => priority switch
    {
        Priority.Emergency => (nowUtc.AddMinutes(30), nowUtc.AddHours(24)),
        Priority.High => (Days(nowUtc, 1), Days(nowUtc, 3)),
        Priority.Normal => (Days(nowUtc, 2), Days(nowUtc, 7)),
        _ => (Days(nowUtc, 5), Days(nowUtc, 20)),
    };

    private static DateTimeOffset Days(DateTimeOffset nowUtc, int days)
    {
        var end = WorkingDays.Add(LocalDate(nowUtc), days).ToDateTime(TimeOnly.FromTimeSpan(EndOfDay));
        return new DateTimeOffset(end, Zone.GetUtcOffset(end)).ToUniversalTime();
    }
}

public sealed record Place(string? Block, int? Floor, string? Area)
{
    public override string ToString() =>
        string.Join(", ", new[] { Block is null ? null : Block.ToUpperInvariant() + " Blok", Floor is null ? null : Floor + ". kat", Area }.OfType<string>());
}

public static partial class Places
{
    private static readonly (string Name, Regex Pattern)[] Areas =
    [
        ("otopark", Rx("otopark|garaj|park yeri")), ("bodrum", Rx("bodrum|siginak")), ("çatı", Rx(@"\bcati|teras")), ("asansör", Rx("asansor")),
        ("merdiven", Rx("merdiven|sahanlik")), ("giriş", Rx(@"giris kapi|ana kapi|dis kapi|antre|apartman giris|\blobi|giris kat")), ("havuz", Rx("havuz")),
        ("bahçe", Rx("bahce|cocuk parki|oyun park|cim|peyzaj")), ("kazan dairesi", Rx("kazan daire")), ("güvenlik", Rx("nizamiye|guvenlik kulube")),
        ("çöp odası", Rx("cop oda|cop konteyn|cop yeri")), ("koridor", Rx("koridor")), ("spor salonu", Rx("spor salon")),
    ];

    /// <summary>Where the message is about. Only what the text says; the sender's own block is used when it names none.</summary>
    public static Place Find(string text)
    {
        var f = TrFold.Fold(text);
        var block = BlockRx().Match(f) is { Success: true } b ? b.Groups[1].Value : null;
        int? floor = FloorRx().Match(f) is { Success: true } k ? int.Parse(k.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture) * (k.Groups["s"].Success ? -1 : 1) : null;
        return new Place(block, floor, Areas.FirstOrDefault(a => a.Pattern.IsMatch(f)).Name);
    }

    private static Regex Rx(string p) => new(p, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    [GeneratedRegex(@"\b([a-z]) ?-? ?blo[kg]", RegexOptions.CultureInvariant)]
    private static partial Regex BlockRx();

    [GeneratedRegex(@"(?<![\w-])(?<s>-|eksi )?(?<n>\d{1,2}) ?[.']? ?(?:inci|nci|uncu|ncu)? ?kat|\bkat ?:? ?(?<s>-|eksi )?(?<n>\d{1,2})\b|(?<![\w-])(?<s>-)(?<n>[1-9])\b", RegexOptions.CultureInvariant)]
    private static partial Regex FloorRx();
}

/// <summary>Subject and priority without a language model: known words and the trained classifier vote together.</summary>
public static class CategoryRules
{
    private static readonly (Category Category, Regex Pattern, int Weight)[] Words =
    [
        (Category.Elevator, Rx("asansor|\\bkabin"), 7),
        (Category.Water, Rx(@"\bsu(?:yu|lar|lari|yun|dan)? |musluk|tesisat|gider|tikan|\bboru|damla|akiti|su sizin|sizinti|rutubet|\brogar|kanalizasyon|hidrofor|\bvana|lavabo|klozet|sifon|su depo"), 3),
        (Category.Electric, Rx(@"elektrik|lamba|ampul|aydinlat|isik|\bisig|sigorta|\bpriz|sensor|jenerator|karanlik|diyafon|goruntulu|zil\b|otomat\w* (?:yan|calis)"), 3),
        (Category.Heating, Rx(@"kalorifer|petek|kombi|kazan|isinma|isinmiyor|\bsoguk|dogal ?gaz|merkezi sistem|pay olcer|\bsicak su|klima"), 4),
        (Category.Cleaning, Rx(@"temizl|\bcop|pisli[kg]|\batik|\bkir(?:li|lenm)|koku(?:yor|su var)|bocek|hamam bocegi|\bfare|ilaclama|paspas|silinme|supur"), 3),
        (Category.Security, Rx(@"guvenlik|kamera|yabanci|supheli|hirsiz|kapi\w* (?:acik|kilit|kapanm|kapatm|calism|bozul)|kilit|kilid|\bkart(?!on)|sifre|bariyer|nizamiye|gorevli yok|\byangin|anahtar|ziyaretci|tanimad"), 3),
        (Category.Parking, Rx(@"otopark|park (?:et|yeri|yap)|garaj|arac|araba|plaka|motosiklet|bisiklet"), 4),
        (Category.Garden, Rx(@"bahce|\bagac|\bcim(?:ler)?\b|cicek|havuz|peyzaj|oyun park|cocuk park|salincak|kaydirak|bank(?:lar)? kiri|sulama"), 4),
        (Category.Noise, Rx(@"gurultu|\bses(?:ler|i|ten)?\b|muzik|matkap|tadilat|havlama|havliyor|\bkopek|komsu|parti|ust kat|alt kat|yuksek ses|balkon\w* (?:sigara|izmarit|silk)"), 4),
        (Category.Dues, Rx(@"aidat|\bborc|odeme|makbuz|dekont|\biban|gecikme|hesap (?:no|ozet|dok)|fatura|para iade|icra|demirbas|bakiye"), 5),
        (Category.Management, Rx(@"toplanti|genel kurul|karar|yonetici|yonetim plan|belge|yazi|sikayet|oneri|dilekce|aidat(?:lar)? (?:neden|artis)|tasin|vekalet"), 2),
    ];

    /// <summary>What the best known word group adds to the classifier's share. Chosen on the training data.</summary>
    private const double WordVote = 0.5;

    public static Category Guess(string text)
    {
        var f = TrFold.Fold(text) + " ";
        var scores = Words.Select(w => (w.Category, Score: w.Pattern.Matches(f).Count * w.Weight)).ToList();
        var total = scores.Sum(s => s.Score);
        var best = scores.MaxBy(s => s.Score);
        var shares = TextModel.Default.Read(text).Subjects;
        return shares.MaxBy(s => s.Value + (total > 0 && s.Key == best.Category ? WordVote * best.Score / total : 0)).Key;
    }

    private static readonly Regex Urgent = Rx(@"\bacil|hemen|hic (?:yok|calismiyor)|tamamen|calismiyor|bozul|kesik|akiyor|kaciriyor|tasiyor|tehlike|donuyoruz|cok kotu|\bbebek|hasta|yasli|engelli|kaliyoruz");
    private static readonly Regex Minor = Rx(@"oneri|rica|musait|zaman bulun|ileride|olsa iyi|bilgi (?:almak|rica)|ogrenmek|soru|acaba|ne zaman|tesekkur");

    public static Priority GuessPriority(string text, Category category)
    {
        var f = TrFold.Fold(text);
        if (Urgent.IsMatch(f) && category is Category.Elevator or Category.Water or Category.Heating or Category.Electric or Category.Security) return Priority.High;
        return Minor.IsMatch(f) || category is Category.Management or Category.Dues ? Priority.Low : Priority.Normal;
    }

    private static Regex Rx(string p) => new(p, RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(1));
}

/// <param name="Texts">The messages of the order, each on its own: a new message is the same fault when it agrees with any one of them.</param>
public sealed record OpenOrder(int Id, Category Category, IReadOnlyList<string> Texts, string? Block, DateTimeOffset CreatedAtUtc);

public sealed record DuplicateHit(int OrderId, double Score, bool Certain);

/// <summary>
/// Finds an open order that a new message is about. A shared fault (the lift of block B) is reported by many neighbours, but
/// joining two different faults hides one of them. So two messages are joined on their own only when they name the same place,
/// the same things and the same trouble; anything less is shown to the manager as a possibility.
/// </summary>
public static partial class Duplicates
{
    public const double PossibleScore = 0.25;
    private static readonly TimeSpan Window = TimeSpan.FromDays(10);

    /// <summary>One for the whole site. Everything else (lift, stairs, entrance, basement, roof) belongs to a block.</summary>
    private static readonly HashSet<string> SiteWide = ["otopark", "havuz", "bahçe", "çöp odası", "güvenlik", "spor salonu", "kazan dairesi"];

    private static readonly (string Name, Regex Pattern)[] Things =
    [
        ("asansör", Rx("asansor")), ("ışık", Rx(@"lamba|\bisi[kg]|aydinlat|ampul|\bspot|karanlik")), ("otomatik", Rx("otomati|sensor")), ("bariyer", Rx("bariyer")), ("kamera", Rx("kamera")),
        ("kapı", Rx(@"\bkapi(?!ci)")), ("kilit", Rx("kilit|kilid|kitlen")), ("kart", Rx(@"\bkart(?!on)")), ("zil", Rx(@"\bzil|diyafon|interkom")), ("düğme", Rx("buton|dugme|tuslari|tuslar|\\btusu")), ("cam", Rx(@"\bcam(?:i|lar|lari)?\b|ayna")),
        ("hidrofor", Rx("hidrofor")), ("çöp kabı", Rx("konteyn|cop (?:kutu|kova|bidon)")), ("su", Rx(@"\bsu(?:yu|yun|lar|lari)?\b|sizinti|\bdamla|islak|golet")), ("gider", Rx(@"gider(?!im)|rogar|lagim")), ("boru", Rx(@"\bboru")),
        ("filtre", Rx("filtre")), ("pompa", Rx("pompa|motor")), ("duş", Rx(@"\bdus(?:u|un|lar|lari)?\b")), ("çim", Rx(@"\bcim")), ("ağaç", Rx(@"\baga[cg]")), ("bank", Rx(@"\bbank(?:lar|i|in|larin|lardan)?\b")), ("direk", Rx("dire[kg]")),
        ("çukur", Rx("cukur")), ("salıncak", Rx("salincak|kaydirak|oyun grub")), ("sulama", Rx("sulama|fiskiy")), ("haşere", Rx(@"\bfare|bocek|sican|\bari\b")), ("korkuluk", Rx("korkuluk|korkulug|trabzan")), ("havalandırma", Rx("havalandir|\\bfan")),
        ("sayaç", Rx("sayac|manometre")), ("kumanda", Rx("kumanda")), ("paspas", Rx("paspas|\\bhali")), ("musluk", Rx("musluk|musluk|muslug|batarya")), ("lavabo", Rx("lavabo|klozet|sifon|tuvalet|kuvet")), ("petek", Rx("petek|kalorifer|kombi")),
    ];

    private static readonly (string Name, Regex Pattern)[] Troubles =
    [
        ("yanmıyor", Rx("yanmiyor|yanmaz|karanlik|(?:lamba|ampul|isik)\\w* (?:\\w+ )?(?:patla|atmis|gitmis|sonuk|bozuk|calismiyor)")), ("yanıp sönüyor", Rx("yanip son|erken son|hemen son|cok kisa|saniyede son")),
        ("çalışmıyor", Rx(@"calismiyor|bozu[kl]|ariza|\bdurdu|duruyor|gitmiyor|hareket etm|susmus|tepki|devre disi|isler degil")), ("kapanmıyor", Rx("kapanm|kitlenm|kilitlenm|acik (?:kal|dur|birak)|kili[td]\\w* (?:tutm|yok|kiri|bozu)")),
        ("açılmıyor", Rx("acilm|acamiyor|kalkmiyor")), ("yavaş", Rx(@"\byavas|\bgec (?:ac|oku|gel)")), ("ses", Rx(@"\bses(?:i|ler|leri|li)?\b|gurultu|tikirti|tikirdama|titri|titres")), ("kırık", Rx("kiril|kirik|catla|kopmus|kopuk|yirtil")),
        ("sızıntı", Rx("sizi|damliyor|damlat|\\baki(?:yor|tiyor)|islak|birik|golet|kacak")), ("tıkalı", Rx("tikal|tikan")), ("su yok", Rx(@"\bsu(?:lar)? (?:\w+ ){0,2}(?:gelm|yok|cikm|akm|verm)|basinc\w* (?:\w+ )?(?:dusuk|yok|az)")),
        ("kirli", Rx(@"kirli|\bpis\b|pislik|yosun|bulanik|yesil|temizlenm")), ("dolu", Rx("tasiyor|tasmis|dolmus|dolu|alinm")), ("koku", Rx("koku|kokuyor")), ("haşere", Rx(@"\bfare|bocek|sican")), ("uzamış", Rx("uzam|bicilm")), ("eğik", Rx("devril|egil|sallan")),
        ("sıcak soğuk", Rx("soguk|sicak")),
    ];

    /// <summary>Something inside one flat; the same words from two flats are two faults.</summary>
    private static readonly Regex Indoors = Rx(@"\b(?:evim|evde|evin|dairem|mutfa|banyo|salonum|odam|balkonum|kombim|muslugum|yatak oda|bizim daire)|\bdaire ?\d|\d+ ?(?:nolu|numarali) daire");

    private static readonly Regex Numbered = Rx(@"\b(\d{1,3}) ?(?:nolu|numarali|no lu)");

    public static DuplicateHit? Find(string text, Category category, string? block, DateTimeOffset nowUtc, IEnumerable<OpenOrder> open)
    {
        ArgumentNullException.ThrowIfNull(open);
        var mine = Read(text);
        DuplicateHit? best = null;
        foreach (var o in open.Where(o => nowUtc - o.CreatedAtUtc <= Window))
            foreach (var t in o.Texts)
            {
                var theirs = Read(t);
                if (!SamePlace(mine, block, theirs, o.Block)) continue;
                var things = Overlap(mine.Things, theirs.Things);
                var score = 0.45 * Cosine(mine.Grams, theirs.Grams) + 0.35 * things + 0.2 * Overlap(mine.Troubles, theirs.Troubles);
                var certain = !mine.Indoors && !theirs.Indoors && mine.Area is not null && mine.Area == theirs.Area && mine.Things.Count > 0 && things >= 1 && mine.Troubles.Overlaps(theirs.Troubles);
                if (certain) score = Math.Max(score, 0.9);
                if ((certain || (o.Category == category || things > 0) && score >= PossibleScore) && (best is null || score > best.Score)) best = new DuplicateHit(o.Id, Math.Min(score, 1), certain);
            }
        return best;
    }

    private sealed record Reading(string? Block, int? Floor, string? Area, HashSet<string> Things, HashSet<string> Troubles, string? Number, bool Indoors, Dictionary<string, int> Grams);

    private static Reading Read(string text)
    {
        var s = TrFold.Speech(text);
        var place = Places.Find(text);
        var number = Numbered.Match(s) is { Success: true } m ? m.Groups[1].Value : null;
        // The pump, the cameras and the barrier stand for their own place.
        var area = place.Area ?? (s.Contains("hidrofor", StringComparison.Ordinal) ? "kazan dairesi" : s.Contains("bariyer", StringComparison.Ordinal) ? "otopark" : null);
        return new Reading(place.Block, place.Floor, area, Names(Things, s), Names(Troubles, s), number, Indoors.IsMatch(s), Grams(text));
    }

    private static bool SamePlace(Reading a, string? blockA, Reading b, string? blockB)
    {
        var wide = a.Area is not null && SiteWide.Contains(a.Area);
        var b1 = a.Block ?? (wide ? null : blockA);
        var b2 = b.Block ?? (wide ? null : blockB);
        if (b1 is not null && b2 is not null && !string.Equals(b1, b2, StringComparison.OrdinalIgnoreCase)) return false;
        // "I walk up to the fourth floor" says nothing about where the lift stands.
        if (a.Area != "asansör" && a.Floor is { } f1 && b.Floor is { } f2 && f1 != f2) return false;
        if (a.Area is { } a1 && b.Area is { } a2 && a1 != a2) return false;
        return a.Number is null || b.Number is null || a.Number == b.Number;
    }

    private static HashSet<string> Names((string Name, Regex Pattern)[] table, string s) => [.. table.Where(t => t.Pattern.IsMatch(s)).Select(t => t.Name)];

    private static double Overlap(HashSet<string> a, HashSet<string> b)
    {
        if (a.Count == 0 || b.Count == 0) return 0;
        var both = a.Count(b.Contains);
        return (double)both / (a.Count + b.Count - both);
    }

    private static Regex Rx(string p) => new(p, RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    private static readonly HashSet<string> Filler =
        ["merhaba", "selam", "iyi", "gunler", "aksamlar", "sabahlar", "lutfen", "rica", "ederim", "tesekkurler", "tesekkur", "bir", "ve", "bu", "da", "de", "icin", "cok", "acaba", "yonetici", "bey", "hanim", "var", "yok", "su", "bizim", "hala", "yine", "blok", "kat"];

    private static Dictionary<string, int> Grams(string text)
    {
        var grams = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var word in Regex.Split(TrFold.Fold(text), @"[^\p{L}\p{N}]+", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
        {
            if (word.Length < 3 || Filler.Contains(word)) continue;
            var w = "_" + (word.Length > 7 ? word[..7] : word);
            for (var i = 0; i + 3 <= w.Length; i++) grams[w.Substring(i, 3)] = grams.GetValueOrDefault(w.Substring(i, 3)) + 1;
        }
        return grams;
    }

    private static double Cosine(Dictionary<string, int> a, Dictionary<string, int> b)
    {
        if (a.Count == 0 || b.Count == 0) return 0;
        double dot = a.Sum(x => (double)x.Value * b.GetValueOrDefault(x.Key));
        return dot / (Math.Sqrt(a.Values.Sum(v => (double)v * v)) * Math.Sqrt(b.Values.Sum(v => (double)v * v)));
    }
}
