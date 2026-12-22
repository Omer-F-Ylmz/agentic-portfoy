using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Avci.Agent;
using Avci.Audit;
using Avci.Core;
using Avci.Fetch;
using Avci.Render;

namespace Tarayici;

/// <summary>The detectors, the absence gate and the draft filter of AVCI on a page that is handed in as text. Nothing is fetched.</summary>
[SupportedOSPlatform("browser")]
public static partial class AvciInBrowser
{
    private static readonly SenderProfile Sender = new("Deniz Örnekçi", "web tasarımcısı", "deniz@tasarim.example", "0555 000 00 00", "https://tasarim.example/isler", "https://tasarim.example/paketler");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [JSExport]
    internal static async Task<string> Audit(string html, string name, string sector, int year)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var url = new Uri("https://ornek-isletme.example/");
        var page = HtmlPage.Parse(new PageSnapshot(url, url, 200, "text/html", new Dictionary<string, string>(), html, [], TimeSpan.FromMilliseconds(180), Encoding.UTF8.GetByteCount(html), false));
        var business = new Business("deneme", name, sector, Website: url.ToString());
        var report = new Auditor().Audit(business, [page], year);
        var elapsed = clock.Elapsed.TotalMilliseconds;
        // Without a model the agent writes its template; the filter that checks a model's text checks this one too.
        var offer = await new OfferAgent(null, Sender).ProposeAsync(business, new RenderedAudit(report, null, null), Channel.Email);
        return JsonSerializer.Serialize(new
        {
            sektor = report.Sector.ToString(),
            bakim = report.Maintenance,
            istemciCizer = report.ClientRendered,
            engel = report.Blocker,
            sure = Math.Round(elapsed, 1),
            bulgular = report.Findings.Select(f => new { id = f.Detector, durum = f.Presence.ToString(), not = f.Note, kanit = f.Evidence.Select(e => new { tur = e.Kind.ToString(), metin = e.Detail }) }),
            taslak = offer.Draft is { } d ? new { konu = d.Subject, metin = d.Body, dayanak = d.FindingIds } : null,
            atlandi = offer.Skipped,
            // The model never sees the page, only what the detectors found. The page is searched here so that a visitor who writes an order into it can see it recognised.
            uyari = offer.InjectionSignals.Union(Omer.AgentKit.Untrusted.DetectInjectionSignals(page.Title + "\n" + page.VisibleText)),
        }, Json);
    }
}
