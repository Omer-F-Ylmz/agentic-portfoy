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

    public AuditReport Audit(Business business, IReadOnlyList<HtmlPage> pages, int? currentYear = null, bool rendered = false, IReadOnlyList<Uri>? requests = null)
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

        var raw = _detectors.Where(d => d.AppliesTo(sector)).Select(d => (Detector: d, Finding: d.Detect(input))).ToList();
        var maintenance = raw.Any(r => r.Detector.Id == MaintenanceId && r.Finding.Presence == Presence.Present);
        var clientRendered = !rendered && Signals.LooksClientRendered(home);

        var homeOk = home.Snapshot.Status is >= 200 and < 300;
        var findings = raw.Select(r => homeOk
            ? Gate(r.Detector, r.Finding, maintenance, clientRendered, blocker)
            : r.Finding with { Presence = Presence.Unknown, Note = blocker }).ToList();
        if (!homeOk) maintenance = false;
        return new AuditReport(business, sector, findings, maintenance, clientRendered, blocker);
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
