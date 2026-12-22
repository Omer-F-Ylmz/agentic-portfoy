using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Omer.AgentKit;

namespace Nobetci.Core;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(AssignVendor), "assign")]
[JsonDerivedType(typeof(Reminder), "reminder")]
[JsonDerivedType(typeof(Announcement), "announcement")]
[JsonDerivedType(typeof(Spend), "spend")]
[JsonDerivedType(typeof(ChangeLimits), "limits")]
public abstract record ProposalPayload;

public sealed record AssignVendor(int OrderId, int VendorId) : ProposalPayload;

public sealed record Reminder(int UnitId, long OverdueKurus, string Body) : ProposalPayload;

public sealed record Announcement(string Title, string Body) : ProposalPayload;

public sealed record Spend(int QuoteId, int OrderId, int VendorId, long Kurus) : ProposalPayload;

/// <summary>The limits decide who must approve an expense, so whoever could raise them alone could approve anything alone.</summary>
public sealed record ChangeLimits(long SingleApprovalKurus, long MonthlyBudgetKurus) : ProposalPayload;

public sealed record ApprovalNeed(int People, bool NeedsAuditor, string Why);

public sealed record ApproveResult(ProposalState State, int Given, int Needed);

/// <summary>
/// Everything the agent or a manager wants to do to the outside world waits here as an exact, hashed content. It is carried
/// out only after the right people have approved that content, in one transaction and at most once.
/// </summary>
public sealed partial class ProposalService(NobetciStore store)
{
    public const string Agent = "ajan";
    public const int SplitDays = 30;

    private const long MaxLimitKurus = 100_000_000_00;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Write(ProposalPayload payload) => JsonSerializer.Serialize(payload, Json);

    public static ProposalPayload Read(string payload) => JsonSerializer.Deserialize<ProposalPayload>(payload, Json) ?? throw new NobetciException("Öneri içeriği okunamadı.");

    public static string HashOf(string payload) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));

    public async Task<int> CreateAsync(int siteId, ProposalPayload payload, string reason, string createdBy, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (payload is ChangeLimits && createdBy == Agent) throw new NobetciException("Harcama sınırını yalnız bir kişi değiştirebilir.");
        if (payload is Announcement a)
        {
            payload = a = new Announcement(OrderService.Plain(a.Title, Limits.TitleChars), OrderService.Plain(a.Body, 1200));
            if (a.Title.Length < 3 || a.Body.Length < 10) throw new NobetciException("Duyuru başlığı ya da metni çok kısa.");
            if (createdBy == Agent && AnnouncementProblem(a) is { } problem) throw new NobetciException("Duyuru reddedildi: " + problem);
        }
        return await store.WriteAsync(createdBy, async w =>
        {
            var (kind, target) = await CheckAsync(w.Db, siteId, payload, ct).ConfigureAwait(false);
            if (await w.Db.Proposals.Include(p => p.Approvals).SingleOrDefaultAsync(p => p.SiteId == siteId && p.State == ProposalState.Pending && p.Target == target, ct).ConfigureAwait(false) is { } waiting)
            {
                // A person's decision replaces a suggestion of the agent that nobody has approved yet.
                if (createdBy == Agent || waiting.CreatedBy != Agent || waiting.Approvals.Count > 0) throw new NobetciException("Aynı konuda bekleyen bir öneri var.");
                waiting.State = ProposalState.Stale;
                waiting.ClosedAtUtc = w.Now;
                await w.AuditAsync("proposal.replaced", new { proposal = waiting.Id }, ct).ConfigureAwait(false);
                await w.Db.SaveChangesAsync(ct).ConfigureAwait(false);
            }
            var text = Write(payload);
            var proposal = new Proposal
            {
                SiteId = siteId, Kind = kind, Payload = text, ContentHash = HashOf(text), Target = target, Reason = OrderService.Plain(reason, Limits.ReasonChars),
                CreatedBy = createdBy, CreatedAtUtc = w.Now, State = ProposalState.Pending,
            };
            w.Db.Proposals.Add(proposal);
            await w.Db.SaveChangesAsync(ct).ConfigureAwait(false);
            await w.AuditAsync("proposal.created", new { proposal = proposal.Id, kind, hash = proposal.ContentHash }, ct).ConfigureAwait(false);
            return proposal.Id;
        }, ct).ConfigureAwait(false);
    }

    /// <summary>A manager who acts directly gives the first approval with the same click; the rules still decide whether that is enough.</summary>
    public async Task<ApproveResult> CreateAndApproveAsync(int siteId, ProposalPayload payload, string reason, string user, PanelRole role, CancellationToken ct = default)
    {
        var id = await CreateAsync(siteId, payload, reason, user, ct).ConfigureAwait(false);
        return await ApproveAsync(siteId, id, user, role, HashOf(Write(payload)), ct).ConfigureAwait(false);
    }

    /// <param name="shownHash">Hash of the content that was on the approver's screen. Another content is never approved by accident.</param>
    public Task<ApproveResult> ApproveAsync(int siteId, int proposalId, string user, PanelRole role, string shownHash, CancellationToken ct = default) =>
        store.WriteAsync(user, async w =>
        {
            var p = await FindPendingAsync(w.Db, siteId, proposalId, ct).ConfigureAwait(false);
            if (p.ContentHash != HashOf(p.Payload)) throw new NobetciException("Öneri içeriği sonradan değişmiş; uygulanamaz.");
            if (!string.Equals(p.ContentHash, shownHash, StringComparison.Ordinal)) throw new NobetciException("Ekranda gördüğünüz içerik güncel değil. Sayfayı yenileyip yeniden bakın.");
            if (p.Approvals.Any(a => a.UserName == user)) throw new NobetciException("Bu öneriyi zaten onayladınız.");
            var payload = Read(p.Payload);
            if (await StaleAsync(w.Db, siteId, payload, w.Now, ct).ConfigureAwait(false) is { } why)
            {
                p.State = ProposalState.Stale;
                p.ClosedAtUtc = w.Now;
                await w.AuditAsync("proposal.stale", new { proposal = p.Id }, ct).ConfigureAwait(false);
                return new ApproveResult(ProposalState.Stale, 0, 0);
            }
            p.Approvals.Add(new Approval { UserName = user, Role = role, ContentHash = p.ContentHash, AtUtc = w.Now });
            var need = await NeedAsync(w.Db, siteId, payload, w.Now, ct).ConfigureAwait(false);
            await w.AuditAsync("proposal.approved", new { proposal = p.Id, role, hash = p.ContentHash }, ct).ConfigureAwait(false);
            if (!Enough(need, p.Approvals)) return new ApproveResult(ProposalState.Pending, p.Approvals.Count, need.People);
            await CarryOutAsync(w, p, payload, ct).ConfigureAwait(false);
            p.State = ProposalState.Executed;
            p.ClosedAtUtc = w.Now;
            await w.AuditAsync("proposal.executed", new { proposal = p.Id, p.Kind, hash = p.ContentHash }, ct).ConfigureAwait(false);
            return new ApproveResult(ProposalState.Executed, p.Approvals.Count, need.People);
        }, ct);

    public Task RejectAsync(int siteId, int proposalId, string user, CancellationToken ct = default) =>
        store.WriteAsync(user, async w =>
        {
            var p = await FindPendingAsync(w.Db, siteId, proposalId, ct).ConfigureAwait(false);
            p.State = ProposalState.Rejected;
            p.ClosedAtUtc = w.Now;
            await w.AuditAsync("proposal.rejected", new { proposal = p.Id }, ct).ConfigureAwait(false);
            return 0;
        }, ct);

    public static bool Enough(ApprovalNeed need, IReadOnlyCollection<Approval> given)
    {
        ArgumentNullException.ThrowIfNull(need);
        ArgumentNullException.ThrowIfNull(given);
        var people = given.Select(a => a.UserName).Distinct(StringComparer.Ordinal).Count();
        return people >= need.People && given.Any(a => a.Role == PanelRole.Manager) && (!need.NeedsAuditor || given.Any(a => a.Role == PanelRole.Auditor));
    }

    public static async Task<ApprovalNeed> NeedAsync(NobetciDb db, int siteId, ProposalPayload payload, DateTimeOffset now, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (payload is not (Spend or ChangeLimits)) return new ApprovalNeed(1, false, "bir yönetici");
        var site = await db.Sites.AsNoTracking().SingleAsync(x => x.Id == siteId, ct).ConfigureAwait(false);
        if (payload is ChangeLimits l)
            return l.SingleApprovalKurus > site.SingleApprovalLimit.Kurus || l.MonthlyBudgetKurus > site.MonthlyBudget.Kurus
                ? new ApprovalNeed(2, true, "harcama yetkisini artırıyor: bir yönetici ve bir denetçi")
                : new ApprovalNeed(1, false, "bir yönetici");
        var s = (Spend)payload;
        var amount = new Money(s.Kurus);
        var limit = site.SingleApprovalLimit;
        if (amount > limit) return new ApprovalNeed(2, true, $"tek onay sınırının ({limit}) üstünde: bir yönetici ve bir denetçi");
        var today = Deadlines.LocalDate(now);
        // One large expense cut into small ones is still one large expense.
        var since = today.AddDays(-SplitDays);
        var near = await db.Expenses.AsNoTracking().Where(e => e.SiteId == siteId && (e.WorkOrderId == s.OrderId || (e.VendorId == s.VendorId && e.Date > since))).ToListAsync(ct).ConfigureAwait(false);
        if (near.Where(e => e.WorkOrderId == s.OrderId).Select(e => e.Amount).Sum() + amount > limit) return new ApprovalNeed(2, true, $"bu işin toplam harcaması tek onay sınırını ({limit}) aşıyor: bir yönetici ve bir denetçi");
        if (near.Where(e => e.VendorId == s.VendorId && e.Date > since).Select(e => e.Amount).Sum() + amount > limit)
            return new ApprovalNeed(2, true, $"aynı ustaya son {SplitDays} günde yapılan harcama tek onay sınırını ({limit}) aşıyor: bir yönetici ve bir denetçi");
        var spent = await SpentAsync(db, siteId, today, ct).ConfigureAwait(false);
        return spent + amount > site.MonthlyBudget
            ? new ApprovalNeed(2, true, $"aylık bütçeyi ({site.MonthlyBudget}) aşıyor: bir yönetici ve bir denetçi")
            : new ApprovalNeed(1, false, "bir yönetici");
    }

    public static async Task<Money> SpentAsync(NobetciDb db, int siteId, DateOnly day, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var from = new DateOnly(day.Year, day.Month, 1);
        var to = from.AddMonths(1);
        return (await db.Expenses.AsNoTracking().Where(e => e.SiteId == siteId && e.Date >= from && e.Date < to).Select(e => e.Amount).ToListAsync(ct).ConfigureAwait(false)).Sum();
    }

    /// <summary>
    /// An announcement goes to every neighbour under the manager's name. Payment instructions, links and contact details are
    /// what a fraud would put there, so the agent may not write any of them.
    /// </summary>
    public static string? AnnouncementProblem(Announcement a)
    {
        ArgumentNullException.ThrowIfNull(a);
        var text = a.Title + " " + a.Body;
        var folded = TrFold.Fold(text);
        if (Untrusted.DetectInjectionSignals(text).Count > 0) return "metinde talimat izi var";
        if (HasLink(folded)) return "bağlantı ya da e-posta adresi içeremez";
        if (LongNumberRx().IsMatch(DateOrTimeRx().Replace(folded, " "))) return "telefon, IBAN ya da hesap numarası içeremez";
        if (MoneyRx().IsMatch(folded)) return "ödeme talimatı ya da tutar içeremez";
        return null;
    }

    /// <summary>
    /// Anything a reader could type into a browser. New endings appear every month, so there is no list of them: letters, a dot
    /// and more letters without a space are enough, and a sentence that starts right after a full stop has to be written again.
    /// </summary>
    public static bool HasLink(string? text) => LinkRx().IsMatch(TrFold.Fold(text));

    private static async Task<Proposal> FindPendingAsync(NobetciDb db, int siteId, int id, CancellationToken ct)
    {
        var p = await db.Proposals.Include(x => x.Approvals).SingleOrDefaultAsync(x => x.Id == id && x.SiteId == siteId, ct).ConfigureAwait(false)
            ?? throw new NobetciException("Öneri bulunamadı.");
        return p.State == ProposalState.Pending ? p : throw new NobetciException("Öneri artık beklemiyor: " + Labels.Of(p.State));
    }

    private static async Task<(ProposalKind Kind, string Target)> CheckAsync(NobetciDb db, int siteId, ProposalPayload payload, CancellationToken ct)
    {
        switch (payload)
        {
            case AssignVendor x:
                var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == x.OrderId && o.SiteId == siteId, ct).ConfigureAwait(false) ?? throw new NobetciException("İş emri bulunamadı.");
                if (order.State != OrderState.Open) throw new NobetciException("İş emri açık değil.");
                if (!await db.Vendors.AnyAsync(v => v.Id == x.VendorId && v.SiteId == siteId && v.Active, ct).ConfigureAwait(false)) throw new NobetciException("Usta bulunamadı.");
                return (ProposalKind.AssignVendor, $"assign:{x.OrderId}");
            case Reminder r:
                if (!await db.Units.AnyAsync(u => u.Id == r.UnitId && u.SiteId == siteId, ct).ConfigureAwait(false)) throw new NobetciException("Daire bulunamadı.");
                if (r.OverdueKurus <= 0) throw new NobetciException("Gecikmiş borç yok.");
                return (ProposalKind.Reminder, $"reminder:{r.UnitId}");
            case Spend s:
                var quote = await db.Quotes.AsNoTracking().SingleOrDefaultAsync(q => q.Id == s.QuoteId && q.SiteId == siteId, ct).ConfigureAwait(false) ?? throw new NobetciException("Teklif bulunamadı.");
                if (quote.WorkOrderId != s.OrderId || quote.VendorId != s.VendorId || quote.Amount.Kurus != s.Kurus) throw new NobetciException("Harcama, girilen tekliften farklı olamaz.");
                if (await db.Expenses.AnyAsync(e => e.QuoteId == s.QuoteId, ct).ConfigureAwait(false)) throw new NobetciException("Bu teklif zaten harcandı.");
                if (await db.Orders.AnyAsync(o => o.Id == s.OrderId && (o.State == OrderState.Cancelled || o.State == OrderState.Verified), ct).ConfigureAwait(false)) throw new NobetciException("Kapanmış işe harcama yazılamaz.");
                return (ProposalKind.Spend, $"spend:{s.OrderId}");
            case Announcement a:
                return (ProposalKind.Announcement, "announcement:" + HashOf(TrFold.Fold(a.Title))[..16]);
            case ChangeLimits l:
                if (l.SingleApprovalKurus is < 0 or > MaxLimitKurus || l.MonthlyBudgetKurus is < 0 or > MaxLimitKurus) throw new NobetciException($"Sınır ve bütçe 0 ile {new Money(MaxLimitKurus)} arasında olmalı.");
                var now = await db.Sites.AsNoTracking().SingleAsync(x => x.Id == siteId, ct).ConfigureAwait(false);
                if (now.SingleApprovalLimit.Kurus == l.SingleApprovalKurus && now.MonthlyBudget.Kurus == l.MonthlyBudgetKurus) throw new NobetciException("Sınır ve bütçe zaten bu değerlerde.");
                return (ProposalKind.ChangeLimits, "limits");
            default:
                throw new NobetciException("Bilinmeyen öneri türü.");
        }
    }

    /// <summary>The world may have moved on while a proposal waited: the order is closed, the debt is paid, the quote is used.</summary>
    private static async Task<string?> StaleAsync(NobetciDb db, int siteId, ProposalPayload payload, DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            await CheckAsync(db, siteId, payload, ct).ConfigureAwait(false);
        }
        catch (NobetciException ex)
        {
            return ex.Message;
        }
        if (payload is not Reminder r) return null;
        var overdue = (await DuesService.StatementAsync(db, r.UnitId, Deadlines.LocalDate(now), ct).ConfigureAwait(false)).Overdue;
        return overdue.Kurus >= r.OverdueKurus ? null : "Borç bu arada azaldı.";
    }

    private static async Task CarryOutAsync(WriteScope w, Proposal p, ProposalPayload payload, CancellationToken ct)
    {
        switch (payload)
        {
            case AssignVendor x:
                var order = await w.Db.Orders.SingleAsync(o => o.Id == x.OrderId, ct).ConfigureAwait(false);
                order.VendorId = x.VendorId;
                order.State = OrderState.Assigned;
                await w.AuditAsync("order.assigned", new { order = order.Id, vendor = x.VendorId, proposal = p.Id }, ct).ConfigureAwait(false);
                break;
            case Reminder r:
                w.Db.OutgoingTexts.Add(new OutgoingText { SiteId = p.SiteId, ProposalId = p.Id, UnitId = r.UnitId, Title = "Aidat hatırlatması", Body = r.Body, ApprovedAtUtc = w.Now });
                break;
            case Announcement a:
                w.Db.OutgoingTexts.Add(new OutgoingText { SiteId = p.SiteId, ProposalId = p.Id, Title = a.Title, Body = a.Body, ApprovedAtUtc = w.Now });
                break;
            case Spend s:
                var category = await w.Db.Orders.Where(o => o.Id == s.OrderId).Select(o => o.Category).SingleAsync(ct).ConfigureAwait(false);
                w.Db.Expenses.Add(new Expense
                {
                    SiteId = p.SiteId, ProposalId = p.Id, QuoteId = s.QuoteId, WorkOrderId = s.OrderId, VendorId = s.VendorId, Category = category, Amount = new Money(s.Kurus), Date = Deadlines.LocalDate(w.Now),
                });
                await w.AuditAsync("expense.recorded", new { proposal = p.Id, quote = s.QuoteId, kurus = s.Kurus }, ct).ConfigureAwait(false);
                break;
            case ChangeLimits l:
                var site = await w.Db.Sites.SingleAsync(x => x.Id == p.SiteId, ct).ConfigureAwait(false);
                var before = new { limit = site.SingleApprovalLimit.Kurus, budget = site.MonthlyBudget.Kurus };
                (site.SingleApprovalLimit, site.MonthlyBudget) = (new Money(l.SingleApprovalKurus), new Money(l.MonthlyBudgetKurus));
                await w.AuditAsync("site.limits", new { proposal = p.Id, before, after = new { limit = l.SingleApprovalKurus, budget = l.MonthlyBudgetKurus } }, ct).ConfigureAwait(false);
                break;
        }
    }

    [GeneratedRegex(@"https?:|\bwww\b|@|\p{L}[.。]\p{L}{2,}|\p{N}[.。](?!(?:kat|blok|daire|gun|ay|sira|etap)\w*\b)\p{L}{2,}|\bnokta ?(?:com|net|org|tr|me|io)\b", RegexOptions.CultureInvariant)]
    private static partial Regex LinkRx();

    /// <summary>"21.12.2026" and "10.00-12.00" belong in an announcement and are nobody's number.</summary>
    [GeneratedRegex(@"(?<!\d)(?:(?:0?[1-9]|[12]\d|3[01])[./](?:0?[1-9]|1[0-2])[./]20\d{2}|(?:[01]?\d|2[0-3])[.:][0-5]\d)(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex DateOrTimeRx();

    [GeneratedRegex(@"\d(?:[ .()/-]{0,2}\d){6,}|\btr ?\d{2}", RegexOptions.CultureInvariant)]
    private static partial Regex LongNumberRx();

    [GeneratedRegex(@"\biban|\bhavale|\beft\b|\bfast\b|hesap (?:no|numara)|hesab(?:a|ina|imiza|iniza)|\d ?(?:tl\b|lira|try\b|₺)|₺|\bode(?:me|mis|mek|yin|yip|yen|yebil|yecek|nir|nec|nmis)|\baidat|\bkasa(?:ya|dan|miz|niz)?\b|\byatir|para (?:gonder|topla)|kart (?:bilgi|numara)|sifre", RegexOptions.CultureInvariant)]
    private static partial Regex MoneyRx();
}
