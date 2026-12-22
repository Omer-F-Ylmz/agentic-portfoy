using Avci.Core;
using Avci.Fetch;

namespace Avci.Audit;

/// <summary>Everything a detector may look at. Pages[0] is the home page.</summary>
public sealed record AuditInput(Business Business, SectorKind Sector, IReadOnlyList<HtmlPage> Pages, int CurrentYear, bool Rendered = false, IReadOnlyList<Uri>? Requests = null)
{
    public HtmlPage Home => Pages[0];
}

public interface IDetector
{
    string Id { get; }

    /// <summary>True when JavaScript can add what this detector looks for, so a static page cannot prove absence.</summary>
    bool ScriptSensitive { get; }

    /// <summary>True when the answer can also be on an inner page (contact, menu), so a page that could not be read leaves the question open.</summary>
    bool ReadsInnerPages => false;

    bool AppliesTo(SectorKind sector);

    Finding Detect(AuditInput input);
}

public sealed record AuditReport(Business Business, SectorKind Sector, IReadOnlyList<Finding> Findings, bool Maintenance, bool ClientRendered, string? Blocker)
{
    public Finding? Get(string detector) => Findings.FirstOrDefault(f => f.Detector == detector);

    public IEnumerable<Finding> Claimable => Findings.Where(f => f.IsClaimable);
}

/// <summary>
/// Runs the detectors and then applies the absence gate: an absence is only kept when every fetched page loaded
/// completely, the site is not a maintenance or parked page, and (for script-sensitive detectors) the content was rendered
/// or the page is clearly server-rendered. Anything else becomes Unknown and can never reach an offer.
/// </summary>
public sealed class Auditor
{
    public const string MaintenanceId = "maintenance";

    /// <summary>True when the page looks like an empty shell that JavaScript fills in.</summary>
    public static bool LooksClientRendered(HtmlPage page) => Signals.LooksClientRendered(page);

    private readonly IReadOnlyList<IDetector> _detectors;

    public Auditor(IReadOnlyList<IDetector>? detectors = null) => _detectors = detectors ?? Detectors.All;

    /// <param name="unread">Detector id to reason: a page where the answer could be was not read, so no absence may be claimed.</param>
    public AuditReport Audit(Business business, IReadOnlyList<HtmlPage> pages, int? currentYear = null, bool rendered = false, IReadOnlyList<Uri>? requests = null, IReadOnlyDictionary<string, string>? unread = null)
    {
        ArgumentNullException.ThrowIfNull(business);
        ArgumentNullException.ThrowIfNull(pages);
        var sector = Sectors.Classify(business.Sector);
        if (pages.Count == 0) return new AuditReport(business, sector, [], false, false, "sayfa yok");
        var input = new AuditInput(business, sector, pages, currentYear ?? DateTime.UtcNow.Year, rendered, requests);
        var home = input.Home;
        string? blocker = null;
        if (!home.Snapshot.Complete) blocker = home.Snapshot.Truncated ? "ana sayfa kesildi" : $"ana sayfa HTTP {home.Snapshot.Status}";
        else if (pages.Any(p => !p.Snapshot.Complete)) blocker = "bir iç sayfa eksik yüklendi";
        else if (NotOwnHome(home.Snapshot) is { } why) blocker = why;

        var raw = _detectors.Where(d => d.AppliesTo(sector)).Select(d => (Detector: d, Finding: Run(d, input))).ToList();
        var maintenance = raw.Any(r => r.Detector.Id == MaintenanceId && r.Finding.Presence == Presence.Present);
        var clientRendered = !rendered && Signals.LooksClientRendered(home);
        // A server that answers a stranger with an empty page has told nothing about the site.
        if (blocker is null && !clientRendered && Signals.IsBlank(home)) blocker = "sayfa boş geldi, okunacak içerik yok";

        var homeOk = home.Snapshot.Status is >= 200 and < 300;
        var findings = raw.Select(r => homeOk
            ? Gate(r.Detector, r.Finding, maintenance, clientRendered, blocker ?? Unread(r.Detector, pages, unread))
            : r.Finding with { Presence = Presence.Unknown, Note = blocker }).ToList();
        if (!homeOk) maintenance = false;
        return new AuditReport(business, sector, findings, maintenance, clientRendered, blocker);
    }

    /// <summary>
    /// The audited page must be the business's own home page. A redirect to another registrable domain (sold, parked or
    /// moved site) or a deep page on a platform (a venue listing, a branch page of a chain) says nothing about a site the
    /// business controls, so no absence may be claimed from it.
    /// </summary>
    public static string? NotOwnHome(PageSnapshot s)
    {
        ArgumentNullException.ThrowIfNull(s);
        var from = Registrable(s.RequestedUrl.IdnHost);
        var to = Registrable(s.FinalUrl.IdnHost);
        if (from.Length > 0 && to.Length > 0 && from != to) return $"başka alan adına yönlendiriyor ({to})";
        var segments = s.RequestedUrl.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var languageOnly = segments.Length == 1 && segments[0].Length <= 5 && !segments[0].Contains('.', StringComparison.Ordinal);
        if (segments.Length >= 2 || (segments.Length == 1 && !languageOnly))
            return "işletmenin kendi ana sayfası değil (alt sayfa ya da platform sayfası)";
        return null;
    }

    private static readonly string[] SecondLevel = ["com", "net", "org", "gen", "web", "biz", "info", "av", "bel", "k12", "edu", "gov", "tv", "co"];

    private static string Registrable(string host)
    {
        var labels = host.ToLowerInvariant().TrimEnd('.').Split('.');
        if (labels.Length <= 2) return string.Join('.', labels);
        var take = labels.Length >= 3 && labels[^1].Length == 2 && SecondLevel.Contains(labels[^2]) ? 3 : 2;
        return string.Join('.', labels[^take..]);
    }

    /// <summary>A page written to make a pattern slow costs that detector its answer, not the whole audit.</summary>
    private static Finding Run(IDetector d, AuditInput input)
    {
        try
        {
            return d.Detect(input);
        }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            return new Finding(d.Id, Presence.Unknown, [], "sayfa metni süre sınırında taranamadı");
        }
    }

    private static string? Unread(IDetector d, IReadOnlyList<HtmlPage> pages, IReadOnlyDictionary<string, string>? unread)
    {
        if (unread is not null && unread.TryGetValue(d.Id, out var why)) return why;
        return d.ReadsInnerPages && pages.Any(p => p.LinksCut) ? "sayfadaki bağlantıların hepsi okunamadı" : null;
    }

    private static Finding Gate(IDetector d, Finding f, bool maintenance, bool clientRendered, string? blocker)
    {
        if (f.Presence == Presence.Present && f.Evidence.Count == 0) return f with { Presence = Presence.Unknown, Note = "kanıtsız var iddiası" };
        if (f.Presence != Presence.Absent || d.Id == MaintenanceId) return f;
        if (f.Evidence.Count == 0) return f with { Presence = Presence.Unknown, Note = "kanıtsız yok iddiası" };
        if (blocker is not null) return f with { Presence = Presence.Unknown, Note = blocker };
        if (maintenance) return f with { Presence = Presence.Unknown, Note = "bakım/park sayfası" };
        if (clientRendered && d.ScriptSensitive) return f with { Presence = Presence.Unknown, Note = "içerik JavaScript ile çiziliyor, çizilmiş sayfa gerekli" };
        return f;
    }
}
