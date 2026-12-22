using System.Globalization;
using System.Text;

namespace Avci.Core;

public enum Presence { Present, Absent, Unknown }

public enum EvidenceKind { Selector, Text, Header, Request, Url, Absence }

public sealed record Evidence(EvidenceKind Kind, string Url, string Detail);

public sealed record Finding(string Detector, Presence Presence, IReadOnlyList<Evidence> Evidence, string? Note = null)
{
    public bool IsClaimable => Presence != Presence.Unknown && Evidence.Count > 0;
}

public sealed record Business(string Id, string Name, string Sector, string? District = null, string? Website = null);

public sealed record PageSnapshot(
    Uri RequestedUrl,
    Uri FinalUrl,
    int Status,
    string ContentType,
    IReadOnlyDictionary<string, string> Headers,
    string Html,
    IReadOnlyList<Uri> Redirects,
    TimeSpan Elapsed,
    long Bytes,
    bool Truncated)
{
    public bool Complete => !Truncated && Status is >= 200 and < 300;
}

public enum SectorKind { Unknown, Beauty, Health, Food, Retail, Service, Lodging, Education, Automotive }

public static class Sectors
{
    private static readonly (string Key, SectorKind Kind)[] Table =
    [
        ("otel", SectorKind.Lodging), ("pansiyon", SectorKind.Lodging), ("hostel", SectorKind.Lodging),
        ("kuafor", SectorKind.Beauty), ("berber", SectorKind.Beauty), ("guzellik", SectorKind.Beauty), ("nail", SectorKind.Beauty),
        ("=spa", SectorKind.Beauty), ("dovme", SectorKind.Beauty), ("estetik", SectorKind.Beauty), ("hair", SectorKind.Beauty),
        ("klinik", SectorKind.Health), ("=dis", SectorKind.Health), ("dishek", SectorKind.Health), ("disci", SectorKind.Health), ("veteriner", SectorKind.Health), ("fizyoterapi", SectorKind.Health),
        ("psikolog", SectorKind.Health), ("diyetisyen", SectorKind.Health), ("optik", SectorKind.Health),
        ("restoran", SectorKind.Food), ("kafe", SectorKind.Food), ("cafe", SectorKind.Food), ("pastane", SectorKind.Food),
        ("firin", SectorKind.Food), ("burger", SectorKind.Food), ("pizza", SectorKind.Food), ("lokanta", SectorKind.Food), ("kebap", SectorKind.Food),
        ("butik", SectorKind.Retail), ("giyim", SectorKind.Retail), ("kuyumcu", SectorKind.Retail), ("ciceki", SectorKind.Retail),
        ("magaza", SectorKind.Retail), ("tesbih", SectorKind.Retail), ("aksesuar", SectorKind.Retail),
        ("tesisat", SectorKind.Service), ("temizlik", SectorKind.Service), ("nakliyat", SectorKind.Service), ("avukat", SectorKind.Service),
        ("muhasebe", SectorKind.Service), ("emlak", SectorKind.Service), ("fotograf", SectorKind.Service),
        ("kurs", SectorKind.Education), ("dershane", SectorKind.Education), ("anaokulu", SectorKind.Education),
        ("=oto", SectorKind.Automotive), ("otomotiv", SectorKind.Automotive), ("otomobil", SectorKind.Automotive), ("lastik", SectorKind.Automotive), ("servis", SectorKind.Automotive),
    ];

    public static SectorKind Classify(string? sector)
    {
        var words = Fold(sector).Split([' ', '-', '/', ',', '.', '&', '(', ')'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var (key, kind) in Table)
            if (words.Any(w => key[0] == '=' ? w == key[1..] : w.StartsWith(key, StringComparison.Ordinal)))
            {
                if (key == "=dis" && words.Any(w => NotTeeth.Any(n => w.StartsWith(n, StringComparison.Ordinal)))) continue;
                return kind;
            }
        return SectorKind.Unknown;
    }

    /// <summary>"diş" (tooth) and "dış" (outer) are the same word without accents: "dış cephe", "dış ticaret", "dış giyim".</summary>
    private static readonly string[] NotTeeth = ["cephe", "ticaret", "giyim", "mekan", "kaplama", "cekim"];

    public static bool NeedsBooking(SectorKind k) => k is SectorKind.Beauty or SectorKind.Health or SectorKind.Food or SectorKind.Lodging;

    public static bool NeedsMenu(SectorKind k) => k is SectorKind.Food;

    public static bool NeedsShop(SectorKind k) => k is SectorKind.Retail;

    public static string Fold(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var lower = text.Trim().ToLower(CultureInfo.GetCultureInfo("tr-TR"));
        var sb = new StringBuilder(lower.Length);
        foreach (var c in lower)
        {
            sb.Append(c switch
            {
                'ç' => 'c', 'ğ' => 'g', 'ı' => 'i', 'ö' => 'o', 'ş' => 's', 'ü' => 'u', 'â' => 'a', 'î' => 'i', 'û' => 'u',
                _ => c,
            });
        }
        return sb.ToString();
    }
}

/// <summary>Businesses that asked not to be contacted. Matched by registrable host and by e-mail address.</summary>
public sealed class SuppressionList
{
    private readonly HashSet<string> _hosts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _emails = new(StringComparer.Ordinal);

    public int Count => _hosts.Count + _emails.Count;

    public void Add(string entry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entry);
        var e = entry.Trim().ToLowerInvariant();
        if (e.Contains('@', StringComparison.Ordinal)) _emails.Add(e);
        else if (NormalizeHost(e) is { } h) _hosts.Add(h);
    }

    public bool Contains(Business business)
    {
        ArgumentNullException.ThrowIfNull(business);
        return business.Website is not null && NormalizeHost(business.Website) is { } h && _hosts.Contains(h);
    }

    public bool ContainsEmail(string email) => _emails.Contains(email.Trim().ToLowerInvariant());

    public static SuppressionList Load(string path)
    {
        var list = new SuppressionList();
        if (!File.Exists(path)) return list;
        foreach (var line in File.ReadLines(path))
        {
            var t = line.Trim();
            if (t.Length > 0 && !t.StartsWith('#')) list.Add(t);
        }
        return list;
    }

    public static string? NormalizeHost(string urlOrHost)
    {
        if (string.IsNullOrWhiteSpace(urlOrHost)) return null;
        var s = urlOrHost.Trim();
        if (!s.Contains("://", StringComparison.Ordinal)) s = "http://" + s;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var u) || string.IsNullOrEmpty(u.Host)) return null;
        var host = u.IdnHost.ToLowerInvariant().TrimEnd('.');
        return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
    }
}
