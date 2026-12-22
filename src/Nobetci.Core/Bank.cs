using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Omer.AgentKit;

namespace Nobetci.Core;

public sealed record StatementRow(string Reference, DateOnly Date, Money Amount, string Sender, string? Iban, string Description);

public sealed record StatementFile(IReadOnlyList<StatementRow> Rows, IReadOnlyList<string> Errors);

/// <summary>Reads a bank statement saved as CSV. Columns are found by their header, because every bank orders them differently.</summary>
public static class StatementCsv
{
    public const int MaxRows = 5000;
    private const string MadeUp = "satir-";
    public const int MaxChars = 4_000_000;

    private static readonly (string Field, string[] Names)[] Headers =
    [
        ("date", ["tarih", "islem tarihi", "date"]),
        ("amount", ["tutar", "islem tutari", "miktar", "amount"]),
        ("sender", ["gonderen", "karsi hesap adi", "ad soyad", "gonderen adi", "unvan"]),
        ("iban", ["iban", "gonderen iban", "karsi iban", "karsi hesap iban"]),
        ("description", ["aciklama", "islem aciklamasi", "description"]),
        ("reference", ["referans", "dekont no", "islem no", "fis no", "reference"]),
    ];

    /// <summary>True for a row that came without the bank's own reference.</summary>
    public static bool IsMadeUp(string reference) => reference.StartsWith(MadeUp, StringComparison.Ordinal);

    public static StatementFile Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > MaxChars) return new StatementFile([], ["Dosya çok büyük."]);
        var lines = Records(text.TrimStart('\uFEFF')).Where(r => r.Exists(c => c.Trim().Length > 0)).ToList();
        if (lines.Count == 0) return new StatementFile([], ["Dosya boş."]);
        var header = lines[0].ConvertAll(c => TrFold.Fold(c));
        var columns = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (field, names) in Headers)
            if (header.FindIndex(h => names.Contains(h)) is >= 0 and var i) columns[field] = i;
        if (!columns.ContainsKey("date") || !columns.ContainsKey("amount") || !columns.ContainsKey("description"))
            return new StatementFile([], ["Başlık satırında tarih, tutar ve açıklama sütunları bulunamadı."]);
        if (lines.Count - 1 > MaxRows) return new StatementFile([], [$"En çok {MaxRows} satır yüklenebilir."]);

        var rows = new List<StatementRow>();
        var errors = new List<string>();
        var repeats = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var n = 1; n < lines.Count; n++)
        {
            var cells = lines[n];
            string Cell(string field, int max) => columns.TryGetValue(field, out var i) && i < cells.Count ? Clean(cells[i], max) : "";
            if (!TrBiz.Core.TrDate.TryParse(Cell("date", 40).Split(' ')[0], out var date))
            {
                errors.Add($"{n + 1}. satır: tarih okunamadı");
                continue;
            }
            Money amount;
            var written = Cell("amount", 40);
            try
            {
                if (!TrNumber.TryParse(written, out var lira)) throw new FormatException();
                amount = Money.FromLira(lira);
            }
            catch (FormatException)
            {
                errors.Add($"{n + 1}. satır: tutar okunamadı" + (TrNumber.IsAmbiguous(written) ? $" ({TrNumber.Problem(written)})" : ""));
                continue;
            }
            var iban = Cell("iban", 40).Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();
            var sender = Cell("sender", 120);
            var description = Cell("description", 300);
            var reference = Cell("reference", 60);
            if (reference.Length == 0)
            {
                // Two identical rows on one day are two payments, so the repeat number is part of the digest.
                var content = $"{date:O}|{amount.Kurus}|{sender}|{iban}|{description}";
                repeats[content] = repeats.GetValueOrDefault(content) + 1;
                reference = MadeUp + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content + "|" + repeats[content])))[..24];
            }
            rows.Add(new StatementRow(reference, date, amount, sender, iban.Length > 0 ? iban : null, description));
        }
        return new StatementFile(rows, errors);
    }

    private static string Clean(string s, int max)
    {
        var t = new string(s.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        return t.Length > max ? t[..max] : t;
    }

    /// <summary>RFC 4180 with the separator taken from the header line.</summary>
    private static IEnumerable<List<string>> Records(string text)
    {
        var firstLine = text.AsSpan(0, text.IndexOf('\n') is >= 0 and var e ? e : text.Length);
        var separator = firstLine.Count(';') >= firstLine.Count(',') ? (firstLine.Count(';') >= firstLine.Count('\t') ? ';' : '\t') : ',';
        var record = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"') cell.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else quoted = false;
                continue;
            }
            if (c == '"' && cell.Length == 0) quoted = true;
            else if (c == separator) { record.Add(cell.ToString()); cell.Clear(); }
            else if (c == '\n')
            {
                record.Add(cell.ToString().TrimEnd('\r'));
                cell.Clear();
                yield return record;
                record = [];
            }
            else cell.Append(c);
        }
        if (cell.Length > 0 || record.Count > 0)
        {
            record.Add(cell.ToString().TrimEnd('\r'));
            yield return record;
        }
    }
}

/// <summary>Digest of a sender's account number under a key that only this installation has. The IBAN itself is never stored.</summary>
public sealed class SenderKeys(byte[] key)
{
    private readonly byte[] _key = key.Length >= 16 ? key : throw new ArgumentException("Anahtar en az 16 bayt olmalı.", nameof(key));

    public string? For(string? iban)
    {
        if (iban is null) return null;
        var compact = new string(iban.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        return compact.Length < 15 ? null : Convert.ToHexStringLower(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(compact)));
    }
}

/// <param name="Left">What the unit owes on the day of the transaction.</param>
/// <param name="OpenAmounts">Single open charges, and sums of the oldest ones, that a payer would normally send.</param>
public sealed record MatchUnit(int Id, string Block, int No, IReadOnlyList<string> Names, IReadOnlyList<string> SenderKeys, Money Left, IReadOnlyList<Money> OpenAmounts)
{
    public string Code => Block.Length == 0 ? No.ToString(CultureInfo.InvariantCulture) : $"{Block}-{No}";
}

public sealed record MatchResult(TransactionState State, int? UnitId, string? Period, IReadOnlyList<int> Candidates, string Reasons);

/// <summary>
/// Decides which unit a payment belongs to. It answers "matched" only when at least one strong sign (unit number in the
/// description, an account a person has confirmed before, or a full name with a fitting amount) points at exactly one unit
/// and no strong sign points anywhere else. Everything else is a suggestion for a person: a payment written to the wrong
/// neighbour is far worse than one that waits.
/// </summary>
public static partial class BankMatcher
{
    public static MatchResult Match(DateOnly date, Money amount, string sender, string description, string? senderKey, IReadOnlyList<MatchUnit> units)
    {
        ArgumentNullException.ThrowIfNull(units);
        if (amount <= Money.Zero) return new MatchResult(TransactionState.Ignored, null, null, [], "giden ödeme");
        var text = Normalize(description);
        var senderText = Normalize(sender);
        var period = Period(text, date);

        var mentions = Mentions(text, units);
        var codes = mentions.Count == 0 ? [] : mentions.Skip(1).Aggregate(new HashSet<int>(mentions[0]), (a, b) => { a.IntersectWith(b); return a; });
        var named = Named(senderText, text, units);
        var known = senderKey is null ? [] : units.Where(u => u.SenderKeys.Contains(senderKey)).Select(u => u.Id).ToHashSet();
        var fitting = units.Where(u => u.OpenAmounts.Contains(amount) || (!u.Left.IsZero && u.Left == amount)).Select(u => u.Id).ToHashSet();

        var reasons = new List<string>();
        string Names(IEnumerable<int> ids) => string.Join(", ", units.Where(u => ids.Contains(u.Id)).Take(4).Select(u => u.Code));
        if (codes.Count > 0) reasons.Add("açıklamada daire: " + Names(codes));
        if (known.Count > 0) reasons.Add("tanınan hesap: " + Names(known));
        if (named.Count > 0) reasons.Add("ad eşleşmesi: " + Names(named));

        if (mentions.Count > 0 && codes.Count == 0)
        {
            var missing = mentions.Exists(m => m.Count == 0);
            reasons.Insert(0, missing ? "açıklamadaki daire sitede yok" : "açıklamada birden çok daire var");
            return new MatchResult(TransactionState.Suggested, null, period, [.. mentions.SelectMany(m => m).Concat(named).Concat(known).Distinct().Take(6)], string.Join("; ", reasons));
        }

        var strong = new[] { codes, known, named }.Where(s => s.Count > 0).ToList();
        if (strong.Count == 0)
        {
            var guess = Similar(senderText, units);
            if (guess.Count > 0) reasons.Add("ad benziyor: " + Names(guess));
            else if (fitting.Count is 1 or 2 or 3)
            {
                guess = [.. fitting.Order()];
                reasons.Add("yalnız tutar uyuyor: " + Names(guess));
            }
            return new MatchResult(guess.Count > 0 ? TransactionState.Suggested : TransactionState.New, null, period, guess, string.Join("; ", reasons));
        }

        var common = strong.Skip(1).Aggregate(new HashSet<int>(strong[0]), (a, b) => { a.IntersectWith(b); return a; });
        if (common.Count == 0)
        {
            reasons.Add("kanıtlar farklı daireleri gösteriyor");
            return new MatchResult(TransactionState.Suggested, null, period, [.. strong.SelectMany(s => s).Distinct().Order().Take(6)], string.Join("; ", reasons));
        }
        if (common.Count > 1 && common.Intersect(fitting).ToList() is [var only])
        {
            reasons.Add("birden çok daireden yalnız birinin borcu tutara uyuyor");
            return new MatchResult(TransactionState.Suggested, null, period, [only, .. common.Where(c => c != only).Order()], string.Join("; ", reasons));
        }
        if (common.Count > 1) return new MatchResult(TransactionState.Suggested, null, period, [.. common.Order().Take(6)], string.Join("; ", reasons));

        var unit = common.Single();
        if (NotDues().IsMatch(text))
        {
            reasons.Add("açıklama aidat dışı bir ödeme olabilir");
            return new MatchResult(TransactionState.Suggested, null, period, [unit], string.Join("; ", reasons));
        }
        if (codes.Count == 0 && ForSomeoneElse().IsMatch(text))
        {
            reasons.Add("başkası adına ödeme olabilir");
            return new MatchResult(TransactionState.Suggested, null, period, [unit], string.Join("; ", reasons));
        }
        var fits = fitting.Contains(unit);
        if (fits) reasons.Add("tutar uyuyor");
        var pointed = codes.Count > 0 || known.Count > 0;
        var sure = pointed ? fits || DuesWord().IsMatch(text) : fits && IsSender(units.First(u => u.Id == unit), senderText);
        if (sure) return new MatchResult(TransactionState.Matched, unit, period, [unit], string.Join("; ", reasons));
        reasons.Add(fits ? "ad gönderenle birebir aynı değil" : "tutar dairenin borcuna uymuyor");
        return new MatchResult(TransactionState.Suggested, null, period, [unit], string.Join("; ", reasons));
    }

    private static string Normalize(string s) => SpaceRx().Replace(NoiseRx().Replace(TrFold.Fold(s), " "), " ").Trim();

    /// <summary>
    /// Every place in the text where a flat is written, each with the units it can mean: "a3" means one, "daire 3" one in every
    /// block, "daire 45" none. What is read is taken out, so one number is not counted twice.
    /// </summary>
    private static List<HashSet<int>> Mentions(string text, IReadOnlyList<MatchUnit> units)
    {
        var mentions = new List<HashSet<int>>();
        var blocks = units.Select(u => TrFold.Fold(u.Block)).ToHashSet(StringComparer.Ordinal);
        var rest = OtherNumberRx().Replace(PeriodRx().Replace(DateRx().Replace(text, " ; "), " ; "), " ; ");
        HashSet<int> Units(string? block, string no) => [.. units.Where(u => u.No == int.Parse(no, CultureInfo.InvariantCulture) && (block is null || TrFold.Fold(u.Block) == block)).Select(u => u.Id)];
        void Take(Regex rx, Func<Match, HashSet<int>?> read) => rest = rx.Replace(rest, m =>
        {
            if (read(m) is not { } set) return m.Value;
            mentions.Add(set);
            return " ; ";
        });

        Take(BlockWordRx(), m => Units(m.Groups["b"].Value, m.Groups["n"].Value));
        Take(NumberFirstRx(), m => Units(m.Groups["b"].Value, m.Groups["n"].Value));
        Take(BlockDashRx(), m =>
        {
            var block = m.Groups["b"].Value;
            if (!blocks.Contains(block)) return null;
            // "d-5" is flat 5 to most people and block D, flat 5 to some.
            return block == "d" ? [.. Units(block, m.Groups["n"].Value), .. Units(null, m.Groups["n"].Value)] : Units(block, m.Groups["n"].Value);
        });
        var alone = LoneBlockRx().Matches(rest).Select(m => m.Groups["b"].Value).Where(blocks.Contains).Distinct().ToList();
        Take(FlatRx(), m => Units(alone is [var b] ? b : null, m.Groups["n"].Value));
        if (mentions.Count == 0 && BareNumberRx().Match(rest) is { Success: true } bare) mentions.Add(Units(null, bare.Groups["n"].Value));
        return mentions;
    }

    /// <summary>Units with a resident whose whole name is there. One shared surname is not a match.</summary>
    private static HashSet<int> Named(string sender, string description, IReadOnlyList<MatchUnit> units)
    {
        var found = new HashSet<int>();
        var senderWords = Words(sender);
        var descriptionWords = Words(description);
        foreach (var u in units)
            foreach (var name in u.Names)
            {
                var parts = Words(TrFold.Fold(name));
                if (parts.Count >= 2 && (parts.IsSubsetOf(senderWords) || parts.IsSubsetOf(descriptionWords))) found.Add(u.Id);
            }
        return found;
    }

    /// <summary>"P. DEMİR" or a name the bank cut short. Good enough to show to a person, never to decide.</summary>
    private static List<int> Similar(string sender, IReadOnlyList<MatchUnit> units)
    {
        var typed = WordRx().Matches(sender).Select(m => m.Value).ToList();
        if (typed.Count is < 2 or > 4 || typed.Max(w => w.Length) < 3) return [];
        var found = units.Where(u => u.Names.Any(n =>
        {
            var parts = WordRx().Matches(TrFold.Fold(n)).Select(m => m.Value).ToList();
            return parts.Count == typed.Count && parts.Zip(typed).All(x => x.First.StartsWith(x.Second, StringComparison.Ordinal));
        })).Select(u => u.Id).ToList();
        return found.Count <= 3 ? found : [];
    }

    /// <summary>The sender's name is exactly a resident's name, with no extra words that would make it another person.</summary>
    private static bool IsSender(MatchUnit unit, string sender)
    {
        var words = Words(sender);
        return words.Count >= 2 && unit.Names.Any(n => Words(TrFold.Fold(n)).SetEquals(words));
    }

    private static HashSet<string> Words(string s) => WordRx().Matches(s).Select(m => m.Value).Where(w => w.Length > 1).ToHashSet(StringComparer.Ordinal);

    private static readonly string[] Months = ["ocak", "subat", "mart", "nisan", "mayis", "haziran", "temmuz", "agustos", "eylul", "ekim", "kasim", "aralik"];

    /// <summary>The month the payer wrote, as yyyy-MM. A month without a year is the latest one that is not far ahead of the payment.</summary>
    internal static string? Period(string text, DateOnly date)
    {
        var numeric = PeriodRx().Matches(text).Where(m => m.Groups["m"].Success).Select(m => (Year: int.Parse(m.Groups["y"].Value, CultureInfo.InvariantCulture), Month: int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture))).ToList();
        var words = PeriodRx().Matches(text).Where(m => m.Groups["w"].Success).Select(m =>
        {
            var month = Array.FindIndex(Months, x => m.Groups["w"].Value.StartsWith(x, StringComparison.Ordinal)) + 1;
            if (m.Groups["wy"].Success) return (Year: int.Parse(m.Groups["wy"].Value, CultureInfo.InvariantCulture), Month: month);
            var year = month > date.AddMonths(2).Month && date.AddMonths(2).Year == date.Year ? date.Year - 1 : date.Year;
            if (date.Month >= 11 && month <= 2) year = date.Year + 1;
            return (Year: year, Month: month);
        }).ToList();
        var all = numeric.Concat(words).Distinct().ToList();
        return all is [var one] && one.Month is >= 1 and <= 12 && Math.Abs(one.Year - date.Year) <= 3 ? $"{one.Year:0000}-{one.Month:00}" : null;
    }

    [GeneratedRegex(@"[^\p{L}\p{N}/.\-:]+", RegexOptions.CultureInvariant)]
    private static partial Regex NoiseRx();

    [GeneratedRegex(" {2,}", RegexOptions.CultureInvariant)]
    private static partial Regex SpaceRx();

    [GeneratedRegex(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex WordRx();

    [GeneratedRegex(@"\b\d{1,2}[./-]\d{1,2}[./-]\d{2,4}\b|\b\d+(?:[.,]\d+)* ?(?:tl|try|lira)\b", RegexOptions.CultureInvariant)]
    private static partial Regex DateRx();

    [GeneratedRegex(@"\b(?<m>\d{1,2})[./-](?<y>20\d{2})\b|\b(?<y>20\d{2})[./-](?<m>\d{1,2})\b|\b(?<w>ocak|subat|mart|nisan|mayis|haziran|temmuz|agustos|eylul|ekim|kasim|aralik)\b(?: ?[./-]? ?(?<wy>20\d{2})\b)?", RegexOptions.CultureInvariant)]
    private static partial Regex PeriodRx();

    [GeneratedRegex(@"\b(?<b>[a-z]) ?-? ?(?:blok|blk|bl)\w*[ .:/\-]*(?:(?:kat|k)[ .:]*\d{1,2}[ .:/\-]*)?(?:(?:daire|dair|d|no|kapi)[ .:/\-]*){0,3}(?<n>\d{1,3})\b(?! ?\. ?kat)", RegexOptions.CultureInvariant)]
    private static partial Regex BlockWordRx();

    /// <summary>"daire 5 b blok", "5 nolu daire b blok".</summary>
    [GeneratedRegex(@"\b(?:(?:daire|dair|d|no|kapi)[ .:/\-]*(?:no|numara)?[ .:/\-]*(?<n>\d{1,3})|(?<n>\d{1,3}) ?(?:nolu|no'lu|numarali|numara)(?: daire)?)[ .:/\-]*(?<b>[a-z]) ?-? ?(?:blok|blk|bl)\b", RegexOptions.CultureInvariant)]
    private static partial Regex NumberFirstRx();

    /// <summary>Phone, plate, reference, instalment, day and week numbers: numbers that are not flats.</summary>
    [GeneratedRegex(@"\bplaka\w*[ .:]*\d{2} ?[a-z]{1,3} ?\d{1,4}\b|\b(?:tel|telefon|gsm|cep|ref|referans|dekont|fis|islem|sira)\w*[ .:no]*[\d ]{3,}|\b0?5\d{2}[ -]?\d{3}[ -]?\d{2}[ -]?\d{2}\b|\b\d{1,2}(?:[-+ ]\d{1,2})?[ .]*(?:taksit\w*|gun(?:u|luk)?|hafta\w*|ay(?:lik|i|in)?|donem\w*|saat|adet|kisi\w*)\b|\b\d{4,}\b(?! ?blok)", RegexOptions.CultureInvariant)]
    private static partial Regex OtherNumberRx();

    /// <summary>Nothing but a number once the usual words are gone: "7", "7 aidat".</summary>
    [GeneratedRegex(@"^(?:[ ;.:/\-]|aidat\w*|odeme\w*|site|apartman|fast|eft|havale|islem\w*)*(?<n>\d{1,3})(?:[ ;.:/\-]|aidat\w*|odeme\w*|site|apartman|nolu)*$", RegexOptions.CultureInvariant)]
    private static partial Regex BareNumberRx();

    [GeneratedRegex(@"\bkomsu|\badina\b|\byerine\b|baskasi|\besi(?:nin|m|yim)?\b|arkadas|kiraci|annem|babam|oglum|kizim|kardes", RegexOptions.CultureInvariant)]
    private static partial Regex ForSomeoneElse();

    [GeneratedRegex(@"\b(?<b>[a-z]) ?[-/.]? ?(?<n>\d{1,3})\b", RegexOptions.CultureInvariant)]
    private static partial Regex BlockDashRx();

    [GeneratedRegex(@"\b(?<b>[a-z]) ?-? ?(?:blok|blk|bl)\b", RegexOptions.CultureInvariant)]
    private static partial Regex LoneBlockRx();

    [GeneratedRegex(@"\b(?:daire|dair|d|no|kapi)(?:[ .:/\-]*(?:no|numara))?[ .:/\-]*(?<n>\d{1,3})\b|\b(?<n>\d{1,3}) ?(?:nolu|no'lu|numarali|numara) daire\b", RegexOptions.CultureInvariant)]
    private static partial Regex FlatRx();

    [GeneratedRegex(@"\biade|\bkira\b|\bkirasi|kira bedel|depozito|kapora|avans|satis bedel|hediye|\busta|tadilat|\btamir|\bboya|katki|bahsis|yanlis|hatali|borc (?:ver|al)|odunc|\bmaas|nakliye|kumanda|\banahtar", RegexOptions.CultureInvariant)]
    private static partial Regex NotDues();

    [GeneratedRegex(@"\baidat|\bayidat|\bgider|\bdemirbas|\byakit|\bisinma|\bortak alan|\bsite\b|\bapartman|\byonetim", RegexOptions.CultureInvariant)]
    private static partial Regex DuesWord();
}
