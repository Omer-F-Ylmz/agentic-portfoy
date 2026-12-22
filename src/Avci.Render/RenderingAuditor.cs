using System.Text;
using Avci.Audit;
using Avci.Core;
using Avci.Fetch;

namespace Avci.Render;

/// <summary>
/// The audit entry point for offers. A static audit runs first; when a script-sensitive detector says Absent (or could
/// not decide because the page is drawn by JavaScript) the home page is rendered and the detectors run again on the drawn
/// DOM plus the requests the browser made. A static Present is kept. An absence from a script-sensitive detector survives
/// only when the rendered page confirms it; without a working renderer it becomes Unknown.
/// </summary>
public sealed class RenderingAuditor(Auditor auditor, IPageRenderer? renderer)
{
    public const string NoRenderNote = "çizilmiş sayfa alınamadı, JavaScript ile eklenmiş olabilir";

    public async Task<RenderedAudit> AuditAsync(Business business, IReadOnlyList<HtmlPage> pages, int? currentYear = null, IReadOnlyDictionary<string, string>? unread = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(business);
        ArgumentNullException.ThrowIfNull(pages);
        var staticReport = auditor.Audit(business, pages, currentYear, unread: unread);
        var sensitive = Detectors.All.Where(d => d.ScriptSensitive).Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
        var needed = pages.Count > 0 && staticReport.Blocker is null && !staticReport.Maintenance
                     && staticReport.Findings.Any(f => sensitive.Contains(f.Detector) && (f.Presence == Presence.Absent || staticReport.ClientRendered));
        if (!needed) return new RenderedAudit(staticReport, null, null);

        RenderResult? render = null;
        string? failure;
        if (renderer is null) failure = "çizici yok";
        else
        {
            render = await renderer.RenderAsync(pages[0].Snapshot.FinalUrl, ct).ConfigureAwait(false);
            failure = render.Ok ? null : render.Failure;
        }
        if (failure is not null || render?.Html is null)
            return new RenderedAudit(Downgrade(staticReport, sensitive, failure ?? "çizilemedi"), render, failure);

        var home = pages[0].Snapshot;
        var drawn = HtmlPage.Parse(home with { FinalUrl = render.Url, Html = render.Html, Bytes = Encoding.UTF8.GetByteCount(render.Html), Truncated = false });
        if (Auditor.LooksClientRendered(drawn))
            return new RenderedAudit(Downgrade(staticReport, sensitive, "çizilmiş sayfa da boş"), render, "çizilmiş sayfa da boş");
        var renderedReport = auditor.Audit(business, [drawn, .. pages.Skip(1)], currentYear, rendered: true, requests: render.Requests, unread: unread);
        if (renderedReport.Blocker is { } moved)
            return new RenderedAudit(Block(staticReport, "çizilince: " + moved), render, null);
        var merged = staticReport.Findings.Select(s =>
        {
            if (!sensitive.Contains(s.Detector) || s.Presence == Presence.Present) return s;
            var r = renderedReport.Get(s.Detector);
            if (r is null) return s;
            if (r.Presence == Presence.Absent && render.BudgetExhausted) return r with { Presence = Presence.Unknown, Note = "sayfa eksiksiz çizilemedi (bütçe, süre ya da kesilen dosya)" };
            return r;
        }).ToList();
        return new RenderedAudit(staticReport with { Findings = merged, ClientRendered = false }, render, null);
    }

    /// <summary>A script sent the visitor somewhere else, so nothing at all may be claimed about this site.</summary>
    private static AuditReport Block(AuditReport report, string why) =>
        report with
        {
            Blocker = why,
            Findings = [.. report.Findings.Select(f => f.Presence == Presence.Absent && f.Detector != Auditor.MaintenanceId ? f with { Presence = Presence.Unknown, Note = why } : f)],
        };

    private static AuditReport Downgrade(AuditReport report, HashSet<string> sensitive, string why) =>
        report with
        {
            Findings = [.. report.Findings.Select(f => sensitive.Contains(f.Detector) && f.Presence == Presence.Absent
                ? f with { Presence = Presence.Unknown, Note = NoRenderNote + " (" + why + ")" }
                : f)],
        };
}

public sealed record RenderedAudit(AuditReport Report, RenderResult? Render, string? RenderFailure)
{
    public bool Rendered => Render?.Ok == true;
}
