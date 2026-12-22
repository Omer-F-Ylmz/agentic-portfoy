using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Avci.Agent;
using Avci.Audit;
using Avci.Core;
using Avci.Fetch;
using Avci.Render;
using Microsoft.Extensions.AI;

namespace Avci.Cli;

public sealed record BatchOptions
{
    public required string InputPath { get; init; }

    public required string OutputDir { get; init; }

    public SenderProfile? Sender { get; init; }

    public string? SuppressionPath { get; init; }

    public IReadOnlyList<Channel> Channels { get; init; } = [Channel.Email, Channel.WhatsApp];

    public int Concurrency { get; init; } = 4;

    public int MaxInnerPages { get; init; } = 3;

    public int? CurrentYear { get; init; }

    public FetchOptions Fetch { get; init; } = new();
}

public sealed record InputBusiness(
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("sector")] string? Sector,
    [property: JsonPropertyName("district")] string? District,
    [property: JsonPropertyName("website")] string? Website);

public sealed record BatchSummary(int Read, int Skipped, int Audited, int Failed, int Drafts, int InvalidLines, int Suppressed, int Claims, int UnknownCells, int ScoredCells);

/// <summary>
/// Audits a JSONL list of businesses and writes results.jsonl plus a Markdown review queue. Restartable: businesses that
/// already have a line in results.jsonl are skipped. Sends nothing.
/// </summary>
public sealed class BatchRunner(BatchOptions options, PoliteFetcher fetcher, IPageRenderer? renderer, IChatClient? chat, TextWriter log)
{
    public const string ResultsFile = "results.jsonl";
    public const string QueueFile = "kuyruk.md";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly UTF8Encoding NoBom = new(false);

    private readonly object _writeLock = new();

    public async Task<BatchSummary> RunAsync(CancellationToken ct = default)
    {
        Directory.CreateDirectory(options.OutputDir);
        var resultsPath = Path.Combine(options.OutputDir, ResultsFile);
        var done = ReadDoneIds(resultsPath);
        var suppression = options.SuppressionPath is { } sp ? SuppressionList.Load(sp) : new SuppressionList();
        var (items, invalid) = ReadInput(options.InputPath);
        var todo = items.Where(b => !done.Contains(b.Id)).ToList();
        log.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{items.Count} işletme okundu, {items.Count - todo.Count} daha önce bitmiş, {invalid} geçersiz satır."));

        var auditor = new RenderingAuditor(new Auditor(), renderer);
        var agent = options.Sender is null ? null : new OfferAgent(chat, options.Sender, suppression);
        var counters = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        using var gate = new SemaphoreSlim(Math.Max(1, options.Concurrency));
        var tasks = todo.Select(async business =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ResultRecord record;
                try
                {
                    record = await ProcessAsync(business, suppression, auditor, agent, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    record = ResultRecord.Empty(business, "hata", ex.GetType().Name + ": " + Trim(ex.Message));
                }
                counters.AddOrUpdate(record.Status, 1, (_, n) => n + 1);
                counters.AddOrUpdate("drafts", record.Drafts.Count, (_, n) => n + record.Drafts.Count);
                Append(resultsPath, record);
                log.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{Plain(record.Id)}: {record.Status}{(record.Detail is null ? "" : " (" + Plain(record.Detail) + ")")}, {record.Drafts.Count} taslak"));
            }
            finally
            {
                gate.Release();
            }
        });
        await Task.WhenAll(tasks).ConfigureAwait(false);

        var all = ReadResults(resultsPath);
        WriteQueue(Path.Combine(options.OutputDir, QueueFile), all);
        var cells = all.Where(r => r.Status == "denetlendi").SelectMany(r => r.Findings).ToList();
        return new BatchSummary(items.Count, items.Count - todo.Count, counters.GetValueOrDefault("denetlendi"), counters.GetValueOrDefault("getirilemedi") + counters.GetValueOrDefault("hata"),
            counters.GetValueOrDefault("drafts"), invalid, counters.GetValueOrDefault("ret listesinde"),
            cells.Count(f => f.Presence == Presence.Absent && f.Claimable), cells.Count(f => f.Presence == Presence.Unknown), cells.Count);
    }

    private async Task<ResultRecord> ProcessAsync(Business business, SuppressionList suppression, RenderingAuditor auditor, OfferAgent? agent, CancellationToken ct)
    {
        if (suppression.Contains(business)) return ResultRecord.Empty(business, "ret listesinde");
        if (string.IsNullOrWhiteSpace(business.Website)) return ResultRecord.Empty(business, "site yok");
        var home = await FetchHomeAsync(business.Website, ct).ConfigureAwait(false);
        if (!home.Ok) return ResultRecord.Empty(business, "getirilemedi", home.Failure + (home.Detail is null ? "" : ": " + Trim(home.Detail)));

        var pages = new List<HtmlPage> { HtmlPage.Parse(home.Page!) };
        var unread = new Dictionary<string, string>(StringComparer.Ordinal);
        var links = InnerLinks(pages[0]).ToList();
        var read = new HashSet<int>();
        for (var i = 0; i < links.Count; i++)
        {
            var kind = Rank(links[i]);
            var inner = i < options.MaxInnerPages ? await fetcher.FetchAsync(links[i], ct).ConfigureAwait(false) : null;
            if (inner?.Page is { Status: >= 200 and < 300 } page)
            {
                pages.Add(HtmlPage.Parse(page));
                read.Add(kind);
            }
            else if (inner is null ? !read.Contains(kind) : inner.Page?.Status is not (404 or 410))
                foreach (var id in InnerKinds[kind].Answers) unread.TryAdd(id, $"iç sayfa {(inner is null ? "sınır dışında kaldı" : "alınamadı")}: {Trim(links[i].AbsolutePath, 80)}");
        }

        var audit = await auditor.AuditAsync(business, pages, options.CurrentYear, unread, ct).ConfigureAwait(false);
        var drafts = new List<DraftRecord>();
        string? skipped = null;
        var signals = new List<string>();
        if (agent is not null)
        {
            foreach (var channel in options.Channels)
            {
                var o = await agent.ProposeAsync(business, audit, channel, ct).ConfigureAwait(false);
                signals.AddRange(o.InjectionSignals);
                skipped ??= o.Skipped;
                if (o.Draft is { } d) drafts.Add(new DraftRecord(d.Channel, d.Subject, d.Body, d.FindingIds, d.Source, d.Provider, o.RejectedAttempts.Count));
            }
        }
        var findings = audit.Report.Findings.Select(f => new FindingRecord(f.Detector, f.Presence, f.IsClaimable, f.Note, [.. f.Evidence.Select(e => e.Kind + " " + e.Url + " — " + e.Detail)])).ToList();
        return new ResultRecord(business.Id, business.Name, business.Sector, business.Website, "denetlendi", null, audit.Report.Sector.ToString(),
            audit.Report.Maintenance, audit.Rendered, audit.RenderFailure, pages.Count, findings, drafts, skipped, [.. signals.Distinct(StringComparer.Ordinal)], DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// The home page as a visitor would get it. Listings often carry an old http:// address or none at all: when the secure
    /// address works, "no HTTPS" would be a false claim, and when only http works, giving up would skip a real site.
    /// </summary>
    internal async Task<FetchResult> FetchHomeAsync(string website, CancellationToken ct)
    {
        var home = await fetcher.FetchAsync(website, ct).ConfigureAwait(false);
        if (home.Ok && home.Page!.FinalUrl.Scheme == Uri.UriSchemeHttp && home.Page.FinalUrl.IsDefaultPort)
        {
            var secure = await fetcher.FetchAsync(new UriBuilder(home.Page.FinalUrl) { Scheme = Uri.UriSchemeHttps, Port = 443 }.Uri, ct).ConfigureAwait(false);
            return secure.Ok && secure.Page!.FinalUrl.Scheme == Uri.UriSchemeHttps ? secure : home;
        }
        if (!home.Ok && !website.Contains("://", StringComparison.Ordinal) && home.Failure is FetchFailure.ConnectFailure or FetchFailure.TlsFailure)
        {
            var plain = await fetcher.FetchAsync("http://" + website.Trim(), ct).ConfigureAwait(false);
            if (plain.Ok) return plain;
        }
        return home;
    }

    /// <summary>What a page is expected to answer, most useful first. Only the first few pages are read, so contact comes before "about us".</summary>
    private static readonly (Regex Path, string[] Answers)[] InnerKinds =
    [
        (Kind("iletisim|contact|bize-?ulas|ulasim"), ["contact", "whatsapp", "social", "booking"]),
        (Kind("randevu|rezervasyon|booking"), ["booking"]),
        (Kind("menu"), ["menu-catalog"]),
        (Kind("shop|magaza|urunler"), ["ecommerce", "menu-catalog"]),
        (Kind("fiyat|hizmet"), []),
        (Kind("hakkimizda|about"), []),
    ];

    private static Regex Kind(string pattern) => new(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    private static int Rank(Uri u)
    {
        var path = Sectors.Fold(Uri.UnescapeDataString(u.AbsolutePath));
        return Array.FindIndex(InnerKinds, k => k.Path.IsMatch(path));
    }

    /// <summary>Same-site links whose path looks like a contact, menu, booking or about page, contact pages first.</summary>
    internal static IEnumerable<Uri> InnerLinks(HtmlPage home)
    {
        var host = SuppressionList.NormalizeHost(home.Snapshot.FinalUrl.ToString());
        return home.Links.Select(l => l.Url)
            .Where(u => (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) && SuppressionList.NormalizeHost(u.ToString()) == host)
            .Where(u => Rank(u) >= 0)
            .Select(u => new Uri(u.GetLeftPart(UriPartial.Path)))
            .Where(u => u.AbsolutePath.TrimEnd('/') != home.Snapshot.FinalUrl.AbsolutePath.TrimEnd('/'))
            .Distinct()
            .OrderBy(Rank);
    }

    private static (List<Business> Items, int Invalid) ReadInput(string path)
    {
        var items = new List<Business>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var invalid = 0;
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            InputBusiness? b;
            try
            {
                b = JsonSerializer.Deserialize<InputBusiness>(line, Json);
            }
            catch (JsonException)
            {
                invalid++;
                continue;
            }
            if (b?.Id is not { Length: > 0 } id || id.Length > 120 || b.Name is not { Length: > 0 } || !seen.Add(id))
            {
                invalid++;
                continue;
            }
            items.Add(new Business(id, Trim(b.Name, 200), Trim(b.Sector ?? "", 100), b.District, b.Website?.Trim()));
        }
        return (items, invalid);
    }

    private static HashSet<string> ReadDoneIds(string path) => ReadResults(path).Select(r => r.Id).ToHashSet(StringComparer.Ordinal);

    private static List<ResultRecord> ReadResults(string path)
    {
        var list = new List<ResultRecord>();
        if (!File.Exists(path)) return list;
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                if (JsonSerializer.Deserialize<ResultRecord>(line, Json) is { } r) list.Add(r);
            }
            catch (JsonException)
            {
            }
        }
        return list;
    }

    private void Append(string path, ResultRecord record)
    {
        var line = JsonSerializer.Serialize(record, Json);
        lock (_writeLock) File.AppendAllText(path, line + "\n", NoBom);
    }

    private static void WriteQueue(string path, List<ResultRecord> all)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# AVCI onay kuyruğu").AppendLine();
        sb.AppendLine("Bu dosya yerel kalır, repoya girmez. Hiçbir taslak otomatik gönderilmez. Göndermeden önce her taslakta:").AppendLine();
        sb.AppendLine("- Kanıt satırlarını siteyi açıp kendin doğrula.");
        sb.AppendLine("- " + OfferAgent.ReviewNote).AppendLine();
        var drafted = all.Where(r => r.Drafts.Count > 0).OrderBy(r => r.Id, StringComparer.Ordinal).ToList();
        sb.AppendLine(CultureInfo.InvariantCulture, $"{all.Count} işletme, {drafted.Count} taslaklı, {all.Count(r => r.Status != "denetlendi")} denetlenemeyen.").AppendLine();
        foreach (var r in drafted)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"## {Md(r.Name)} ({Md(r.Id)})").AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"Site: {Md(r.Website ?? "")} · sektör: {Md(r.Sector)} · çizildi: {(r.Rendered ? "evet" : "hayır")}");
            if (r.InjectionSignals.Count > 0) sb.AppendLine("Uyarı: site içeriğinde talimat enjeksiyonu izi var (" + string.Join(", ", r.InjectionSignals) + "). Taslak bundan etkilenmez ama siteye dikkatli bak.");
            sb.AppendLine().AppendLine("Kanıtlı eksikler:").AppendLine();
            var ids = r.Drafts.SelectMany(d => d.FindingIds).Distinct(StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
            foreach (var f in r.Findings.Where(f => ids.Contains(f.Detector)))
                sb.AppendLine(CultureInfo.InvariantCulture, $"- `{f.Detector}`: {Md(string.Join(" | ", f.Evidence))}");
            foreach (var d in r.Drafts)
            {
                sb.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"**{d.Channel}** ({d.Source}{(d.Provider is null ? "" : ", " + d.Provider)}, {d.RejectedAttempts} ret){(d.Subject.Length > 0 ? " — konu: " + Md(d.Subject) : "")}").AppendLine();
                sb.AppendLine("```text").AppendLine(d.Body.Replace("```", "'''", StringComparison.Ordinal)).AppendLine("```");
            }
            sb.AppendLine();
        }
        var failed = all.Where(r => r.Status != "denetlendi").ToList();
        if (failed.Count > 0)
        {
            sb.AppendLine("## Denetlenemeyenler").AppendLine();
            foreach (var r in failed) sb.AppendLine(CultureInfo.InvariantCulture, $"- {Md(r.Name)} ({Md(r.Id)}): {Md(r.Status)}{(r.Detail is null ? "" : " — " + Md(r.Detail))}");
        }
        File.WriteAllText(path, sb.ToString(), NoBom);
    }

    private static string Md(string s) => Regex.Replace(Plain(s), @"[\\<>\[\]`*_#|~&!]", m => "\\" + m.Value, RegexOptions.None, TimeSpan.FromMilliseconds(200));

    /// <summary>Control characters from a site or a map listing could move the cursor or recolour the operator's terminal.</summary>
    private static string Plain(string s) => new(s.Select(c => char.IsControl(c) ? ' ' : c).ToArray());

    private static string Trim(string s, int max = 300) => s.Length > max ? s[..max] : s;
}

public sealed record FindingRecord(string Detector, Presence Presence, bool Claimable, string? Note, IReadOnlyList<string> Evidence);

public sealed record DraftRecord(Channel Channel, string Subject, string Body, IReadOnlyList<string> FindingIds, string Source, string? Provider, int RejectedAttempts);

public sealed record ResultRecord(
    string Id,
    string Name,
    string Sector,
    string? Website,
    string Status,
    string? Detail,
    string? SectorKind,
    bool Maintenance,
    bool Rendered,
    string? RenderFailure,
    int Pages,
    IReadOnlyList<FindingRecord> Findings,
    IReadOnlyList<DraftRecord> Drafts,
    string? Skipped,
    IReadOnlyList<string> InjectionSignals,
    DateTimeOffset At)
{
    public static ResultRecord Empty(Business b, string status, string? detail = null) =>
        new(b.Id, b.Name, b.Sector, b.Website, status, detail, null, false, false, null, 0, [], [], null, [], DateTimeOffset.UtcNow);
}
