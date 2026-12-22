using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Nobetci.Agent;
using Nobetci.Core;
using Omer.AgentKit;

namespace Nobetci.Web.Pages.Panel;

public sealed class LoginModel(PanelUsers users, AttemptGuard guard, NobetciStore store) : PageModel
{
    [BindProperty] public string? Name { get; set; }
    [BindProperty] public string? Password { get; set; }
    public string? Error { get; private set; }

    public IActionResult OnGet() => User.Identity?.IsAuthenticated == true ? LocalRedirect("/panel") : Page();

    public async Task<IActionResult> OnPostAsync(string? returnUrl, CancellationToken ct)
    {
        // The longest real name has 40 characters; a longer one is not looked at any further.
        var name = OrderService.Plain(Name, 41);
        var subject = $"giris:{name}|{ClientAddress.Key(HttpContext.Connection.RemoteIpAddress)}";
        var user = users.Find(name);
        if (guard.IsLocked(subject))
        {
            Error = "Çok fazla hatalı deneme yapıldı. Yarım saat sonra yeniden deneyin.";
            return Page();
        }
        if (!SecretHash.Verify(Password, user?.PasswordHash) || user is null)
        {
            guard.Failed(subject);
            // The typed name may be a password typed into the wrong box, so only known names are written down.
            await store.WriteAsync(user?.Name ?? "bilinmeyen", async w => { await w.AuditAsync("login.failed", new { }, ct); return 0; }, ct);
            Error = "Kullanıcı adı ya da parola yanlış.";
            return Page();
        }
        guard.Succeeded(subject);
        await store.WriteAsync(user.Name, async w => { await w.AuditAsync("login", new { user.Role }, ct); return 0; }, ct);
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, user.Name), new Claim(ClaimTypes.Role, user.Role.ToString()), new Claim(PanelUsers.StampClaim, PanelUsers.StampOf(user))], CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
        return LocalRedirect(Url.IsLocalUrl(returnUrl) ? returnUrl : "/panel");
    }
}

public sealed class LogoutModel : PageModel
{
    public IActionResult OnGet() => LocalRedirect("/panel");

    public async Task<IActionResult> OnPostAsync()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return LocalRedirect("/panel/giris");
    }
}

public sealed record Window(int UnitId, string Code, int No, bool Emergency, int OpenJobs, Money Overdue)
{
    public string Css => (Emergency ? "win alarm" : OpenJobs > 0 ? "win lamp" : "win") + (Overdue.IsZero ? "" : " shutter");

    public string Label
    {
        get
        {
            var parts = new List<string>();
            if (Emergency) parts.Add("acil iş var");
            else if (OpenJobs > 0) parts.Add($"{OpenJobs} açık iş");
            if (!Overdue.IsZero) parts.Add($"{Overdue} gecikmiş");
            return $"Daire {Code}: " + (parts.Count == 0 ? "bekleyen bir şey yok" : string.Join(", ", parts));
        }
    }
}

public sealed record BlockView(string Name, IReadOnlyList<IReadOnlyList<Window>> Floors);

public sealed class SummaryModel(NobetciStore store, SiteContext site) : PanelPage(store, site)
{
    public IReadOnlyList<BlockView> Blocks { get; private set; } = [];
    public IReadOnlyList<WorkOrder> Emergencies { get; private set; } = [];
    public IReadOnlyList<WorkOrder> Late { get; private set; } = [];
    public int Waiting { get; private set; }
    public int Untriaged { get; private set; }
    public int BankOpen { get; private set; }
    public int LateUnits { get; private set; }
    public Money LateTotal { get; private set; }
    public Money Spent { get; private set; }
    public Money Budget { get; private set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        await using var db = Store.Read();
        var now = Store.Time.GetUtcNow();
        var today = Deadlines.LocalDate(now);
        var active = await db.Orders.AsNoTracking().Include(o => o.Messages).Where(o => o.SiteId == SiteId && (o.State == OrderState.Open || o.State == OrderState.Assigned || o.State == OrderState.InProgress))
            .OrderBy(o => o.CompleteDueUtc).ToListAsync(ct);
        Emergencies = active.FindAll(o => o.Priority == Priority.Emergency);
        Late = active.FindAll(o => o.Priority != Priority.Emergency && o.BreachedAtUtc is not null);
        Waiting = await db.Proposals.CountAsync(p => p.SiteId == SiteId && p.State == ProposalState.Pending, ct);
        Untriaged = await db.Messages.CountAsync(m => m.SiteId == SiteId && m.TriagedAtUtc == null, ct);
        BankOpen = await db.Transactions.CountAsync(t => t.SiteId == SiteId && (t.State == TransactionState.New || t.State == TransactionState.Suggested), ct);
        Budget = await db.Sites.AsNoTracking().Where(s => s.Id == SiteId).Select(s => s.MonthlyBudget).SingleAsync(ct);
        Spent = await ProposalService.SpentAsync(db, SiteId, today, ct);

        var jobs = active.SelectMany(o => o.Messages.Select(m => (m.UnitId, Order: o))).ToLookup(x => x.UnitId, x => x.Order);
        var balances = (await DuesService.BalancesAsync(db, SiteId, today, ct)).ToDictionary(b => b.UnitId, b => b.Statement.Overdue);
        LateUnits = balances.Count(b => !b.Value.IsZero);
        LateTotal = balances.Values.Sum();
        var units = await db.Units.AsNoTracking().Where(u => u.SiteId == SiteId).ToListAsync(ct);
        Blocks = [.. units.GroupBy(u => u.Block).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => new BlockView(g.Key,
            [.. g.GroupBy(u => u.Floor).OrderByDescending(f => f.Key).Select(f => (IReadOnlyList<Window>)[.. f.OrderBy(u => u.No).Select(u =>
            {
                var mine = jobs[u.Id].Distinct().ToList();
                return new Window(u.Id, u.Code, u.No, mine.Exists(o => o.Priority == Priority.Emergency), mine.Count, balances[u.Id]);
            })])]))];
    }
}

public sealed class OrdersModel(NobetciStore store, SiteContext site) : PanelPage(store, site)
{
    public bool All { get; private set; }
    public IReadOnlyList<WorkOrder> Orders { get; private set; } = [];
    public IReadOnlyList<ResidentMessage> Untriaged { get; private set; } = [];

    public async Task OnGetAsync(string? goster, CancellationToken ct)
    {
        All = goster == "hepsi";
        await using var db = Store.Read();
        var q = db.Orders.AsNoTracking().Include(o => o.Messages).Include(o => o.Vendor).Where(o => o.SiteId == SiteId);
        if (!All) q = q.Where(o => o.State == OrderState.Open || o.State == OrderState.Assigned || o.State == OrderState.InProgress || o.State == OrderState.Done);
        Orders = [.. (await q.OrderByDescending(o => o.Id).Take(300).ToListAsync(ct)).OrderByDescending(o => OrderFlow.IsActive(o.State)).ThenByDescending(o => o.Priority).ThenBy(o => o.CompleteDueUtc)];
        Untriaged = await db.Messages.AsNoTracking().Where(m => m.SiteId == SiteId && m.TriagedAtUtc == null).OrderBy(m => m.Id).Take(50).ToListAsync(ct);
    }
}

public sealed class OrderModel(NobetciStore store, SiteContext site, OrderService orders, ProposalService proposals) : PanelPage(store, site)
{
    public WorkOrder Order { get; private set; } = null!;
    public IReadOnlyDictionary<int, string> UnitCodes { get; private set; } = new Dictionary<int, string>();
    public IReadOnlyList<Vendor> Vendors { get; private set; } = [];
    public IReadOnlyList<(Quote Quote, string Vendor, bool Spent)> Quotes { get; private set; } = [];

    /// <summary>Another open order that may be the same fault; a person decides.</summary>
    public WorkOrder? Twin { get; private set; }

    public async Task<IActionResult> OnGetAsync(int id, CancellationToken ct)
    {
        await using var db = Store.Read();
        var order = await db.Orders.AsNoTracking().Include(o => o.Messages).Include(o => o.Vendor).SingleOrDefaultAsync(o => o.Id == id && o.SiteId == SiteId, ct);
        if (order is null) return NotFound();
        Order = order;
        UnitCodes = (await db.Units.AsNoTracking().Where(u => u.SiteId == SiteId).ToListAsync(ct)).ToDictionary(u => u.Id, u => u.Code);
        var vendors = await db.Vendors.AsNoTracking().Where(v => v.SiteId == SiteId).OrderBy(v => v.Name).ToListAsync(ct);
        Vendors = [.. vendors.Where(v => v.Active).OrderByDescending(v => v.Category == order.Category)];
        var spent = await db.Expenses.AsNoTracking().Where(e => e.WorkOrderId == id).Select(e => e.QuoteId).ToListAsync(ct);
        Quotes = [.. (await db.Quotes.AsNoTracking().Where(q => q.WorkOrderId == id).ToListAsync(ct)).OrderBy(q => q.Amount).Select(q => (q, vendors.First(v => v.Id == q.VendorId).Name, spent.Contains(q.Id)))];
        if (OrderFlow.IsActive(order.State))
        {
            var open = (await TriageAgent.OpenAsync(db, SiteId, ct)).FindAll(o => o.Id != id);
            var hit = order.Messages.Select(m => Duplicates.Find(m.Text, order.Category, UnitCodes.GetValueOrDefault(m.UnitId)?.Split('-') is [var block, _] ? block : null, order.CreatedAtUtc, open)).OfType<DuplicateHit>().MaxBy(h => h.Score);
            if (hit is not null) Twin = await db.Orders.AsNoTracking().SingleAsync(o => o.Id == hit.OrderId, ct);
        }
        return Page();
    }

    public Task<IActionResult> OnPostJoinAsync(int id, int intoId, CancellationToken ct) => ActAsync(CanEdit ? Back(intoId) : Back(id), async () =>
    {
        await orders.JoinAsync(SiteId, id, intoId, UserName, ct);
        return "İşler birleştirildi.";
    });

    public Task<IActionResult> OnPostSplitAsync(int id, int messageId, CancellationToken ct) => ActAsync(Back(id), async () =>
        $"Mesaj ayrı bir iş oldu: iş {await orders.SplitAsync(SiteId, messageId, UserName, ct)}.");

    public Task<IActionResult> OnPostMoveAsync(int id, OrderState to, CancellationToken ct) => ActAsync(Back(id), async () =>
    {
        await orders.MoveAsync(SiteId, id, to, UserName, ct);
        return "Durum değişti: " + Labels.Of(to);
    });

    public Task<IActionResult> OnPostCorrectAsync(int id, Category category, Priority priority, CancellationToken ct) => ActAsync(Back(id), async () =>
    {
        if (!Enum.IsDefined(category) || !Enum.IsDefined(priority)) throw new NobetciException("Konu ya da öncelik geçersiz.");
        await orders.CorrectAsync(SiteId, id, category, priority, UserName, ct);
        return "Konu ve öncelik kaydedildi.";
    });

    public Task<IActionResult> OnPostQuoteAsync(int id, int vendorId, string? amount, string? note, CancellationToken ct) => ActAsync(Back(id), async () =>
    {
        await orders.AddQuoteAsync(SiteId, id, vendorId, ReadMoney(amount), note ?? "", UserName, ct);
        return "Teklif kaydedildi.";
    });

    public Task<IActionResult> OnPostAssignAsync(int id, int vendorId, CancellationToken ct) => ActAsync(Back(id), () => ProposeAndApproveAsync(new AssignVendor(id, vendorId), "Yönetici atadı", "Usta atandı.", ct));

    public Task<IActionResult> OnPostSpendAsync(int id, int quoteId, CancellationToken ct) => ActAsync(Back(id), async () =>
    {
        Quote? quote;
        await using (var db = Store.Read()) quote = await db.Quotes.AsNoTracking().SingleOrDefaultAsync(q => q.Id == quoteId && q.WorkOrderId == id && q.SiteId == SiteId, ct);
        if (quote is null) throw new NobetciException("Teklif bulunamadı.");
        return await ProposeAndApproveAsync(new Spend(quote.Id, id, quote.VendorId, quote.Amount.Kurus), "Yönetici teklifi seçti", $"{quote.Amount} harcama kaydedildi.", ct);
    });

    private async Task<string> ProposeAndApproveAsync(ProposalPayload payload, string reason, string done, CancellationToken ct)
    {
        var r = await proposals.CreateAndApproveAsync(SiteId, payload, reason, UserName, Role, ct);
        return r.State == ProposalState.Executed ? done : $"Onayınız alındı ({r.Given}/{r.Needed}). Denetçi de onaylayınca uygulanacak.";
    }

    private static string Back(int id) => $"/panel/isler/{id}";
}

public sealed record ProposalView(Proposal Proposal, string Title, IReadOnlyList<(string Name, string Value)> Fields, ApprovalNeed? Need, bool MineGiven);

public sealed class ApprovalsModel(NobetciStore store, SiteContext site, ProposalService proposals, Watch watch) : PanelPage(store, site)
{
    public IReadOnlyList<ProposalView> Pending { get; private set; } = [];
    public IReadOnlyList<ProposalView> Closed { get; private set; } = [];
    public IReadOnlyList<(OutgoingText Text, string To)> Texts { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct)
    {
        await using var db = Store.Read();
        var now = Store.Time.GetUtcNow();
        var units = (await db.Units.AsNoTracking().Where(u => u.SiteId == SiteId).ToListAsync(ct)).ToDictionary(u => u.Id, u => u.Code);
        var vendors = await db.Vendors.AsNoTracking().Where(v => v.SiteId == SiteId).ToDictionaryAsync(v => v.Id, v => v.Name, ct);
        // One proposal can be closed by a colleague between two queries and would then be in both lists.
        var pending = await db.Proposals.AsNoTracking().Include(p => p.Approvals).Where(p => p.SiteId == SiteId && p.State == ProposalState.Pending).OrderBy(p => p.Kind).ThenBy(p => p.Id).Take(200).ToListAsync(ct);
        var waiting = pending.Select(p => p.Id).ToHashSet();
        var closed = await db.Proposals.AsNoTracking().Include(p => p.Approvals).Where(p => p.SiteId == SiteId && p.State != ProposalState.Pending && !waiting.Contains(p.Id)).OrderByDescending(p => p.Id).Take(20).ToListAsync(ct);
        var payloads = pending.Concat(closed).ToDictionary(p => p.Id, p => ProposalService.Read(p.Payload));
        var settings = await db.Sites.AsNoTracking().SingleAsync(s => s.Id == SiteId, ct);
        var ids = payloads.Values.Select(p => p switch { AssignVendor a => a.OrderId, Spend s => s.OrderId, _ => 0 }).Where(i => i > 0).Distinct().ToList();
        var orders = await db.Orders.AsNoTracking().Where(o => ids.Contains(o.Id)).ToDictionaryAsync(o => o.Id, ct);

        async Task<ProposalView> ViewAsync(Proposal p, bool open)
        {
            var payload = payloads[p.Id];
            string Order(int id) => orders.TryGetValue(id, out var o) ? $"#{id} {o.Title} ({o.Location})" : "#" + id;
            string Vendor(int id) => vendors.GetValueOrDefault(id, "#" + id);
            (string, IReadOnlyList<(string, string)>) shown = payload switch
            {
                AssignVendor a => ("Usta atama: " + Vendor(a.VendorId), [("İş emri", Order(a.OrderId)), ("Usta", Vendor(a.VendorId))]),
                Spend s => ("Harcama: " + new Money(s.Kurus), [("İş emri", Order(s.OrderId)), ("Ödenecek", Vendor(s.VendorId)), ("Tutar", new Money(s.Kurus).ToString())]),
                Reminder r => ("Aidat hatırlatması: " + units.GetValueOrDefault(r.UnitId, "?"), [("Daire", units.GetValueOrDefault(r.UnitId, "?")), ("Metin", r.Body)]),
                ChangeLimits l => ("Harcama yetkisi değişikliği", [("Tek onay sınırı", Change(open, settings.SingleApprovalLimit, l.SingleApprovalKurus)), ("Aylık bütçe", Change(open, settings.MonthlyBudget, l.MonthlyBudgetKurus))]),
                Announcement a => ("Duyuru: " + a.Title, [("Başlık", a.Title), ("Metin", a.Body)]),
                _ => ("Öneri", []),
            };
            return new ProposalView(p, shown.Item1, shown.Item2, open ? await ProposalService.NeedAsync(db, SiteId, payload, now, ct) : null, p.Approvals.Any(a => a.UserName == UserName));
        }

        var a = new List<ProposalView>();
        foreach (var p in pending) a.Add(await ViewAsync(p, true));
        var b = new List<ProposalView>();
        foreach (var p in closed) b.Add(await ViewAsync(p, false));
        (Pending, Closed) = (a, b);
        Texts = [.. (await db.OutgoingTexts.AsNoTracking().Where(t => t.SiteId == SiteId).OrderByDescending(t => t.Id).Take(20).ToListAsync(ct)).Select(t => (t, t.UnitId is { } u ? "Daire " + units.GetValueOrDefault(u, "?") : "Bütün sakinler"))];
    }

    private static string Change(bool open, Money now, long wanted) => open && now.Kurus != wanted ? $"{now} yerine {new Money(wanted)}" : new Money(wanted).ToString();

    public Task<IActionResult> OnPostApproveAsync(int proposalId, string? hash, CancellationToken ct) => ActAsync(Back, async () =>
    {
        var r = await proposals.ApproveAsync(SiteId, proposalId, UserName, Role, hash ?? "", ct);
        return r.State switch
        {
            ProposalState.Executed => "Onaylandı ve uygulandı.",
            ProposalState.Stale => throw new NobetciException("Öneri artık geçerli değil: anlattığı durum bu arada değişmiş. Uygulanmadı."),
            _ => $"Onayınız alındı ({r.Given}/{r.Needed}). Bir onay daha gerekiyor.",
        };
    }, managerOnly: false);

    public Task<IActionResult> OnPostRejectAsync(int proposalId, CancellationToken ct) => ActAsync(Back, async () =>
    {
        await proposals.RejectAsync(SiteId, proposalId, UserName, ct);
        return "Öneri reddedildi.";
    }, managerOnly: false);

    public Task<IActionResult> OnPostAnnounceAsync(string? title, string? body, CancellationToken ct) => ActAsync(Back, async () =>
    {
        await proposals.CreateAsync(SiteId, new Announcement(title ?? "", body ?? ""), "Yönetici yazdı", UserName, ct);
        return "Duyuru öneri olarak eklendi. Metni son kez okuyup onaylayın.";
    });

    public Task<IActionResult> OnPostRoundAsync(CancellationToken ct) => ActAsync(Back, async () =>
    {
        var r = await watch.RoundAsync(ct) ?? throw new NobetciException("Nöbet turu şu anda zaten çalışıyor.");
        var made = r.ByModel + r.ByRules;
        return made == 0 ? "Tur bitti: yeni öneri yok." : $"Tur bitti: {made} yeni öneri var.";
    });

    private const string Back = "/panel/onaylar";
}

public sealed class DuesModel(NobetciStore store, SiteContext site, DuesService dues) : PanelPage(store, site)
{
    public IReadOnlyList<UnitBalance> Balances { get; private set; } = [];
    public DateOnly Today { get; private set; }
    public decimal Rate { get; private set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        Today = Deadlines.LocalDate(Store.Time.GetUtcNow());
        await using var db = Store.Read();
        Balances = await DuesService.BalancesAsync(db, SiteId, Today, ct);
        Rate = await DuesService.CurrentRateAsync(db, SiteId, ct);
    }

    public Task<IActionResult> OnPostIssueAsync(string? period, string? title, string? amount, DateOnly dueDate, CancellationToken ct) => ActAsync("/panel/aidat", async () =>
    {
        var n = await dues.IssueAsync(SiteId, period ?? "", title ?? "", ReadMoney(amount), dueDate, UserName, ct);
        return n == 0 ? "Bu dönem için aynı adla borç zaten yazılmış; yeni kayıt yok." : $"{n} daireye borç yazıldı.";
    });
}

public sealed class UnitModel(NobetciStore store, SiteContext site, DuesService dues, ProposalService proposals) : PanelPage(store, site)
{
    public Unit Unit { get; private set; } = null!;
    public Statement Statement { get; private set; } = null!;
    public IReadOnlyList<Payment> Payments { get; private set; } = [];
    public IReadOnlyList<ResidentMessage> Messages { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(int id, CancellationToken ct)
    {
        await using var db = Store.Read();
        var unit = await db.Units.AsNoTracking().Include(u => u.Residents).SingleOrDefaultAsync(u => u.Id == id && u.SiteId == SiteId, ct);
        if (unit is null) return NotFound();
        Unit = unit;
        Statement = await DuesService.StatementAsync(db, id, Deadlines.LocalDate(Store.Time.GetUtcNow()), ct);
        Payments = await db.Payments.AsNoTracking().Where(p => p.UnitId == id).OrderByDescending(p => p.Date).ThenByDescending(p => p.Id).Take(60).ToListAsync(ct);
        Messages = await db.Messages.AsNoTracking().Where(m => m.UnitId == id).OrderByDescending(m => m.Id).Take(30).ToListAsync(ct);
        return Page();
    }

    public Task<IActionResult> OnPostPayAsync(int id, string? amount, DateOnly date, CancellationToken ct) => ActAsync(Back(id), async () =>
    {
        var money = ReadMoney(amount);
        await dues.RecordPaymentAsync(SiteId, id, money, date, null, UserName, ct);
        return $"{money} ödeme kaydedildi.";
    });

    public Task<IActionResult> OnPostRemindAsync(int id, CancellationToken ct) => ActAsync(Back(id), async () =>
    {
        UnitBalance? balance;
        await using (var db = Store.Read()) balance = (await DuesService.BalancesAsync(db, SiteId, Deadlines.LocalDate(Store.Time.GetUtcNow()), ct, id)).SingleOrDefault();
        var text = balance is null ? null : DuesService.ReminderFor(balance, CurrentSite.Name);
        if (text is null) throw new NobetciException("Bu dairenin gecikmiş borcu yok.");
        await proposals.CreateAsync(SiteId, text, "Yönetici istedi", UserName, ct);
        return "Hatırlatma metni hazır; Onaylar sayfasında bekliyor.";
    });

    private static string Back(int id) => $"/panel/aidat/{id}";
}

public sealed class BankModel(NobetciStore store, SiteContext site, BankService bank) : PanelPage(store, site)
{
    public const int MaxFileBytes = 4 * 1024 * 1024;

    public IReadOnlyList<BankTransaction> Open { get; private set; } = [];
    public IReadOnlyList<BankTransaction> Decided { get; private set; } = [];
    public IReadOnlyList<Unit> Units { get; private set; } = [];

    public string Code(int? unitId) => Units.FirstOrDefault(u => u.Id == unitId)?.Code ?? "";

    public async Task OnGetAsync(CancellationToken ct)
    {
        await using var db = Store.Read();
        Units = [.. (await db.Units.AsNoTracking().Where(u => u.SiteId == SiteId).ToListAsync(ct)).OrderBy(u => u.Block, StringComparer.Ordinal).ThenBy(u => u.No)];
        var q = db.Transactions.AsNoTracking().Where(t => t.SiteId == SiteId);
        Open = await q.Where(t => t.State == TransactionState.New || t.State == TransactionState.Suggested).OrderBy(t => t.Date).ThenBy(t => t.Id).Take(200).ToListAsync(ct);
        Decided = await q.Where(t => t.State == TransactionState.Matched || t.State == TransactionState.Ignored).OrderByDescending(t => t.Date).ThenByDescending(t => t.Id).Take(100).ToListAsync(ct);
    }

    public bool Demo => CurrentSite.Demo;

    public IActionResult OnGetSample() => Demo
        ? File(Encoding.UTF8.GetBytes("\uFEFF" + Nobetci.Web.Demo.Statement(Deadlines.LocalDate(Store.Time.GetUtcNow()))), "text/csv", "ornek-ekstre.csv")
        : NotFound();

    public Task<IActionResult> OnPostUploadAsync(IFormFile? file, CancellationToken ct) => ActAsync(Back, async () =>
    {
        if (file is null || file.Length == 0) throw new NobetciException("Önce bir CSV dosyası seçin.");
        if (file.Length > MaxFileBytes) throw new NobetciException("Dosya 4 MB'tan büyük olamaz.");
        using var memory = new MemoryStream();
        await file.CopyToAsync(memory, ct);
        var r = await bank.ImportAsync(SiteId, UploadedText.Decode(memory.ToArray()), UserName, ct);
        if (r.Added == 0 && r.AlreadyThere == 0 && r.Errors.Count > 0) throw new NobetciException("Ekstre okunamadı: " + r.Errors[0]);
        return $"{r.Added} yeni hareket: {r.Matched} kendiliğinden eşleşti, {r.Suggested} öneri." + (r.AlreadyThere > 0 ? $" {r.AlreadyThere} hareket zaten kayıtlıydı." : "") +
               (r.Errors.Count > 0 ? $" {r.Errors.Count} satır atlandı ({string.Join("; ", r.Errors.Take(3))})." : "");
    });

    /// <summary>One list of flats serves every row. A list in each row made the page of a large site megabytes long.</summary>
    public Task<IActionResult> OnPostConfirmAsync(int transactionId, string? flat, CancellationToken ct) => ActAsync(Back, async () =>
    {
        List<Unit> units;
        await using (var db = Store.Read()) units = await db.Units.AsNoTracking().Where(u => u.SiteId == SiteId).ToListAsync(ct);
        var wanted = TrFold.Fold(flat).Replace(" ", "", StringComparison.Ordinal);
        var unit = units.Find(u => TrFold.Fold(u.Code) == wanted) ?? throw new NobetciException("Bu kodla bir daire yok. Listeden seçin ya da daireyi listedeki gibi yazın.");
        await bank.ConfirmAsync(SiteId, transactionId, unit.Id, UserName, ct);
        return "Ödeme daireye yazıldı.";
    });

    public Task<IActionResult> OnPostIgnoreAsync(int transactionId, CancellationToken ct) => ActAsync(Back, async () =>
    {
        await bank.IgnoreAsync(SiteId, transactionId, UserName, ct);
        return "Hareket aidat dışı olarak işaretlendi.";
    });

    public Task<IActionResult> OnPostUndoAsync(int transactionId, CancellationToken ct) => ActAsync(Back, async () =>
    {
        await bank.UndoAsync(SiteId, transactionId, UserName, ct);
        return "Karar geri alındı; hareket yeniden bekliyor.";
    });

    private const string Back = "/panel/banka";
}

public sealed class ReportModel(NobetciStore store, SiteContext site, ReportWriter writer) : PanelPage(store, site)
{
    public IReadOnlyList<string> Periods { get; private set; } = [];
    public MonthlyReport? Report { get; private set; }
    public IReadOnlyDictionary<string, string> Facts { get; private set; } = new Dictionary<string, string>();
    public string Suggested { get; private set; } = "";

    public async Task OnGetAsync(string? donem, CancellationToken ct)
    {
        await using var db = Store.Read();
        Periods = await db.Reports.AsNoTracking().Where(r => r.SiteId == SiteId).OrderByDescending(r => r.Period).Select(r => r.Period).ToListAsync(ct);
        Suggested = Deadlines.LocalDate(Store.Time.GetUtcNow()).ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
        var wanted = donem ?? Periods.FirstOrDefault();
        Report = await db.Reports.AsNoTracking().SingleOrDefaultAsync(r => r.SiteId == SiteId && r.Period == wanted, ct);
        if (Report is not null) Facts = JsonSerializer.Deserialize<Dictionary<string, string>>(Report.FactsJson)!;
    }

    public Task<IActionResult> OnPostAsync(string? period, CancellationToken ct) => ActAsync("/panel/rapor", async () =>
    {
        var r = await writer.WriteAsync(SiteId, period ?? "", UserName, ct);
        return $"{r.Period} raporu hazır.";
    });
}

public sealed class LogModel(NobetciStore store, SiteContext site) : PanelPage(store, site)
{
    public IReadOnlyList<AuditEntry> Entries { get; private set; } = [];
    public long Count { get; private set; }
    public long? Broken { get; private set; }
    public string Head { get; private set; } = "";
    private Dictionary<int, string> _units = [];
    private Dictionary<int, string> _vendors = [];

    public string Details(AuditEntry e) => Labels.OfDetails(e.Data, (field, id) => (field == "unit" ? _units : field == "vendor" ? _vendors : []).GetValueOrDefault(id));

    public async Task OnGetAsync(CancellationToken ct)
    {
        Broken = await Store.FirstBrokenAuditRowAsync(ct);
        await using var db = Store.Read();
        Entries = await db.Audit.AsNoTracking().OrderByDescending(e => e.Seq).Take(100).ToListAsync(ct);
        Count = Entries.Count == 0 ? 0 : Entries[0].Seq;
        Head = Entries.Count == 0 ? AuditChain.Genesis : Entries[0].Hash;
        _units = (await db.Units.AsNoTracking().ToListAsync(ct)).ToDictionary(u => u.Id, u => u.Code);
        _vendors = await db.Vendors.AsNoTracking().ToDictionaryAsync(v => v.Id, v => v.Name, ct);
    }

    public async Task<IActionResult> OnGetDownloadAsync(CancellationToken ct)
    {
        await using var db = Store.Read();
        var sb = new StringBuilder();
        await foreach (var e in db.Audit.AsNoTracking().OrderBy(e => e.Seq).AsAsyncEnumerable().WithCancellation(ct)) sb.Append(JsonSerializer.Serialize(e, JsonSerializerOptions.Web)).Append('\n');
        return File(Encoding.UTF8.GetBytes(sb.ToString()), "application/x-ndjson", "nobetci-kayitlar.jsonl");
    }
}

public sealed class SiteModel(NobetciStore store, SiteContext site, SiteService sites, PrivacyService privacy, ProposalService proposals) : PanelPage(store, site)
{
    public Site Settings { get; private set; } = null!;
    public decimal Fee { get; private set; }

    /// <summary>A change of the limits that still waits for the auditor.</summary>
    public ChangeLimits? WaitingLimits { get; private set; }
    public IReadOnlyList<Unit> Units { get; private set; } = [];
    public IReadOnlyList<Vendor> Vendors { get; private set; } = [];

    /// <summary>Codes that were just made. They are on this one page only and cannot be read back later.</summary>
    public IReadOnlyList<(string Unit, string Code)> NewCodes { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct)
    {
        await using var db = Store.Read();
        Settings = await db.Sites.AsNoTracking().SingleAsync(s => s.Id == SiteId, ct);
        Fee = await DuesService.CurrentRateAsync(db, SiteId, ct);
        var waiting = await db.Proposals.AsNoTracking().SingleOrDefaultAsync(p => p.SiteId == SiteId && p.State == ProposalState.Pending && p.Kind == ProposalKind.ChangeLimits, ct);
        WaitingLimits = waiting is null ? null : ProposalService.Read(waiting.Payload) as ChangeLimits;
        Units = [.. (await db.Units.AsNoTracking().Include(u => u.Residents).Where(u => u.SiteId == SiteId).ToListAsync(ct)).OrderBy(u => u.Block, StringComparer.Ordinal).ThenBy(u => u.No)];
        Vendors = await db.Vendors.AsNoTracking().Where(v => v.SiteId == SiteId).OrderByDescending(v => v.Active).ThenBy(v => v.Name).ToListAsync(ct);
    }

    public Task<IActionResult> OnPostSettingsAsync(string? name, string? fee, string? limit, string? budget, CancellationToken ct) => ActAsync(Back, async () =>
    {
        if (!TrNumber.TryParse((fee ?? "").Trim(), out var percent)) throw new NobetciException("Gecikme tazminatı okunamadı. Örnek: 5 ya da 2,5");
        var limits = new ChangeLimits(ReadMoney(limit).Kurus, ReadMoney(budget).Kurus);
        await sites.UpdateAsync(SiteId, name, percent / 100m, UserName, ct);
        CurrentSite.Name = OrderService.Plain(name, 80);
        Site now;
        await using (var db = Store.Read()) now = await db.Sites.AsNoTracking().SingleAsync(s => s.Id == SiteId, ct);
        if (now.SingleApprovalLimit.Kurus == limits.SingleApprovalKurus && now.MonthlyBudget.Kurus == limits.MonthlyBudgetKurus) return "Ayarlar kaydedildi.";
        ApproveResult r;
        try
        {
            r = await proposals.CreateAndApproveAsync(SiteId, limits, "Yönetici ayarlardan değiştirdi", UserName, Role, ct);
        }
        catch (NobetciException ex)
        {
            // The name and the late fee are stored by now; the message must not sound as if nothing was.
            return "Site adı ve gecikme tazminatı kaydedildi, harcama yetkisi değişmedi: " + ex.Message;
        }
        return r.State == ProposalState.Executed ? "Ayarlar kaydedildi." : "Ayarlar kaydedildi. Harcama yetkisini artıran değişiklik denetçinin onayını bekliyor.";
    });

    public Task<IActionResult> OnPostBlockAsync(string? block, int floors, int perFloor, CancellationToken ct) => ActAsync(Back, async () => $"{await sites.AddBlockAsync(SiteId, block, floors, perFloor, UserName, ct)} daire eklendi.");

    public Task<IActionResult> OnPostResidentAsync(int unitId, string? name, string? phone, bool isOwner, CancellationToken ct) => ActAsync(Back, async () =>
    {
        await sites.AddResidentAsync(SiteId, unitId, name, phone, isOwner, UserName, ct);
        return "Kişi eklendi.";
    });

    public Task<IActionResult> OnPostEraseAsync(int residentId, bool sure, CancellationToken ct) => ActAsync(Back, async () =>
    {
        if (!sure) throw new NobetciException("Silme geri alınamaz; önce onay kutusunu işaretleyin.");
        var r = await privacy.EraseResidentAsync(SiteId, residentId, UserName, ct);
        return r.Found ? $"Kişi silindi. {r.Messages} mesajın ve {r.Transactions} banka hareketinin içeriği de silindi." : throw new NobetciException("Kişi bulunamadı.");
    });

    public Task<IActionResult> OnPostVendorAsync(string? name, Category category, CancellationToken ct) => ActAsync(Back, async () =>
    {
        if (!Enum.IsDefined(category)) throw new NobetciException("Konu geçersiz.");
        await sites.AddVendorAsync(SiteId, name, category, UserName, ct);
        return "Usta eklendi.";
    });

    public Task<IActionResult> OnPostVendorActiveAsync(int vendorId, bool active, CancellationToken ct) => ActAsync(Back, async () =>
    {
        await sites.SetVendorActiveAsync(SiteId, vendorId, active, UserName, ct);
        return active ? "Usta yeniden kullanımda." : "Usta artık önerilmeyecek.";
    });

    /// <param name="unitId">One flat, or null for every flat that has no code yet.</param>
    public async Task<IActionResult> OnPostCodesAsync(int? unitId, CancellationToken ct)
    {
        if (!CanEdit || !ModelState.IsValid) return await ActAsync(Back, () => Task.FromResult(""));
        await OnGetAsync(ct);
        var targets = Units.Where(u => unitId is null ? u.AccessCodeHash is null : u.Id == unitId).ToList();
        if (targets.Count == 0) return await ActAsync(Back, () => throw new NobetciException(unitId is null ? "Kodu olmayan daire yok." : "Daire bulunamadı."));
        var codes = targets.ConvertAll(_ => AccessCodes.New());
        var hashes = new string[codes.Count];
        // Each hash is slow on purpose, so all cores share the work.
        await Task.WhenAll(Enumerable.Range(0, codes.Count).Select(i => Task.Run(() => hashes[i] = SecretHash.Create(codes[i]), ct)));
        await sites.SetAccessCodesAsync(SiteId, targets.Select((u, i) => (u.Id, hashes[i])).ToDictionary(x => x.Id, x => x.Item2), UserName, ct);
        NewCodes = [.. targets.Select((u, i) => (u.Code, codes[i]))];
        await OnGetAsync(ct);
        return Page();
    }

    private const string Back = "/panel/site";
}
