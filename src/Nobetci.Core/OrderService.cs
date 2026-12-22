using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;

namespace Nobetci.Core;

/// <param name="DuplicateOf">Order this message was joined to, when it reports a fault that is already open.</param>
public sealed record TriageDecision(Category Category, Priority Priority, string Title, string Location, string DecidedBy, int? DuplicateOf = null);

public sealed record IntakeResult(int MessageId, string TrackingCode, EmergencyHit? Emergency, int? OrderId);

public sealed record TrackingView(string State, string Category, DateTimeOffset ReceivedAtUtc, bool Emergency);

public sealed class OrderService(NobetciStore store)
{
    private const string CodeAlphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

    /// <summary>A second click on the button, or a page sent again on a bad line, comes within this time.</summary>
    public static readonly TimeSpan SameMessage = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Saves a message. An emergency gets its work order in the same transaction, before any model is asked; anything else
    /// waits for triage. The same words from the same flat within <see cref="SameMessage"/> are the same message.
    /// </summary>
    public Task<IntakeResult> ReceiveAsync(int siteId, int unitId, string text, CancellationToken ct = default)
    {
        var clean = Plain(text, Limits.MessageChars);
        if (clean.Length < 3) throw new NobetciException("Mesaj çok kısa.");
        var hit = EmergencyRules.Check(clean);
        return store.WriteAsync("sakin", async w =>
        {
            var unit = await w.Db.Units.SingleOrDefaultAsync(u => u.Id == unitId && u.SiteId == siteId, ct).ConfigureAwait(false) ?? throw new NobetciException("Daire bulunamadı.");
            var since = w.Now - SameMessage;
            var twin = await w.Db.Messages.AsNoTracking().Where(m => m.UnitId == unitId && m.Text == clean && m.ReceivedAtUtc > since).OrderBy(m => m.Id).FirstOrDefaultAsync(ct).ConfigureAwait(false);
            if (twin is not null) return new IntakeResult(twin.Id, twin.TrackingCode, hit, twin.WorkOrderId);
            var message = new ResidentMessage { SiteId = siteId, UnitId = unitId, Text = clean, ReceivedAtUtc = w.Now, TrackingCode = RandomNumberGenerator.GetString(CodeAlphabet, 10) };
            w.Db.Messages.Add(message);
            WorkOrder? order = null;
            if (hit is not null)
            {
                var place = Places.Find(clean);
                order = NewOrder(siteId, new TriageDecision(hit.Category, Priority.Emergency, EmergencyTitle(hit.Kind), Where(place, unit), "rule"), w.Now);
                order.Messages.Add(message);
                message.TriagedAtUtc = w.Now;
                w.Db.Orders.Add(order);
            }
            await w.Db.SaveChangesAsync(ct).ConfigureAwait(false);
            await w.AuditAsync("message.received", new { message = message.Id, unit = unitId, emergency = hit?.Kind }, ct).ConfigureAwait(false);
            if (order is not null) await w.AuditAsync("order.opened", new { order = order.Id, order.Category, order.Priority, by = "rule" }, ct).ConfigureAwait(false);
            return new IntakeResult(message.Id, message.TrackingCode, hit, order?.Id);
        }, ct);
    }

    /// <summary>Carries out a triage decision. The rules here hold whatever the model said.</summary>
    public Task<int> ApplyAsync(int messageId, TriageDecision decision, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return store.WriteAsync("ajan", async w =>
        {
            var message = await w.Db.Messages.SingleOrDefaultAsync(m => m.Id == messageId, ct).ConfigureAwait(false) ?? throw new NobetciException("Mesaj bulunamadı.");
            if (message.WorkOrderId is { } done) return done;
            message.TriagedAtUtc = w.Now;
            if (decision.DuplicateOf is { } existing)
            {
                var target = await w.Db.Orders.SingleOrDefaultAsync(o => o.Id == existing && o.SiteId == message.SiteId, ct).ConfigureAwait(false);
                // An emergency is not tucked into an ordinary order.
                if (target is not null && OrderFlow.IsActive(target.State) && (decision.Priority != Priority.Emergency || target.Priority == Priority.Emergency))
                {
                    if (decision.Priority > target.Priority) Raise(target, decision.Priority, w.Now);
                    message.WorkOrderId = target.Id;
                    message.Duplicate = true;
                    await w.AuditAsync("message.joined", new { message = message.Id, order = target.Id }, ct).ConfigureAwait(false);
                    return target.Id;
                }
            }
            var order = NewOrder(message.SiteId, decision, w.Now);
            order.Messages.Add(message);
            w.Db.Orders.Add(order);
            await w.Db.SaveChangesAsync(ct).ConfigureAwait(false);
            await w.AuditAsync("order.opened", new { order = order.Id, order.Category, order.Priority, by = decision.DecidedBy }, ct).ConfigureAwait(false);
            return order.Id;
        }, ct);
    }

    public Task MoveAsync(int siteId, int orderId, OrderState to, string user, CancellationToken ct = default) =>
        store.WriteAsync(user, async w =>
        {
            var order = await FindAsync(w, siteId, orderId, ct).ConfigureAwait(false);
            if (!OrderFlow.Can(order.State, to)) throw new NobetciException("Bu durum değişikliği yapılamaz.");
            if (to == OrderState.Assigned && order.VendorId is null) throw new NobetciException("Önce usta atanmalı.");
            var from = order.State;
            order.State = to;
            order.CompletedAtUtc = to is OrderState.Done or OrderState.Verified ? order.CompletedAtUtc ?? w.Now : null;
            order.CancelledAtUtc = to == OrderState.Cancelled ? w.Now : null;
            if (to == OrderState.Open) order.VendorId = null;
            await w.AuditAsync("order.moved", new { order = order.Id, from, to }, ct).ConfigureAwait(false);
            return 0;
        }, ct);

    /// <summary>A person says two orders are about one fault. The messages move, the emptied order is closed, and the more urgent priority stays.</summary>
    public Task JoinAsync(int siteId, int orderId, int intoId, string user, CancellationToken ct = default) =>
        store.WriteAsync(user, async w =>
        {
            if (orderId == intoId) throw new NobetciException("Bir iş kendisiyle birleştirilemez.");
            var from = await FindAsync(w, siteId, orderId, ct).ConfigureAwait(false);
            var into = await FindAsync(w, siteId, intoId, ct).ConfigureAwait(false);
            if (!OrderFlow.IsActive(from.State) || !OrderFlow.IsActive(into.State)) throw new NobetciException("Yalnız süren işler birleştirilebilir.");
            if (from.VendorId is not null || await w.Db.Quotes.AnyAsync(q => q.WorkOrderId == orderId, ct).ConfigureAwait(false)) throw new NobetciException("Bu işe usta atanmış ya da teklif girilmiş; öbür işi bununla birleştirin.");
            var messages = await w.Db.Messages.Where(m => m.WorkOrderId == orderId).ToListAsync(ct).ConfigureAwait(false);
            foreach (var m in messages) (m.WorkOrderId, m.Duplicate) = (intoId, true);
            if (from.Priority > into.Priority) Raise(into, from.Priority, from.CreatedAtUtc);
            from.State = OrderState.Cancelled;
            from.CancelledAtUtc = w.Now;
            await w.AuditAsync("order.joined", new { order = orderId, into = intoId, messages = messages.Count }, ct).ConfigureAwait(false);
            return 0;
        }, ct);

    /// <summary>Undoes a wrong join: the message gets an order of its own.</summary>
    public Task<int> SplitAsync(int siteId, int messageId, string user, CancellationToken ct = default) =>
        store.WriteAsync(user, async w =>
        {
            var message = await w.Db.Messages.SingleOrDefaultAsync(m => m.Id == messageId && m.SiteId == siteId, ct).ConfigureAwait(false) ?? throw new NobetciException("Mesaj bulunamadı.");
            if (message is not { Duplicate: true, WorkOrderId: { } oldId }) throw new NobetciException("Bu mesaj zaten kendi işinde.");
            var old = await FindAsync(w, siteId, oldId, ct).ConfigureAwait(false);
            var unit = await w.Db.Units.SingleAsync(u => u.Id == message.UnitId, ct).ConfigureAwait(false);
            var order = NewOrder(siteId, new TriageDecision(old.Category, CategoryRules.GuessPriority(message.Text, old.Category), $"{Labels.Of(old.Category)}: {Plain(message.Text, 70)}", Where(Places.Find(message.Text), unit), "manager"), w.Now);
            w.Db.Orders.Add(order);
            await w.Db.SaveChangesAsync(ct).ConfigureAwait(false);
            (message.WorkOrderId, message.Duplicate) = (order.Id, false);
            await w.AuditAsync("message.split", new { message = messageId, from = oldId, order = order.Id }, ct).ConfigureAwait(false);
            return order.Id;
        }, ct);

    /// <summary>A manager's correction. Lowering an emergency is allowed for a person, never for the agent.</summary>
    public Task CorrectAsync(int siteId, int orderId, Category category, Priority priority, string user, CancellationToken ct = default) =>
        store.WriteAsync(user, async w =>
        {
            var order = await FindAsync(w, siteId, orderId, ct).ConfigureAwait(false);
            var before = new { order.Category, order.Priority };
            order.Category = category;
            if (order.Priority != priority)
            {
                order.Priority = priority;
                (order.AssignDueUtc, order.CompleteDueUtc) = Deadlines.For(priority, order.CreatedAtUtc);
            }
            order.DecidedBy = "manager";
            await w.AuditAsync("order.corrected", new { order = order.Id, before, after = new { category, priority } }, ct).ConfigureAwait(false);
            return 0;
        }, ct);

    public Task<int> AddQuoteAsync(int siteId, int orderId, int vendorId, Money amount, string note, string user, CancellationToken ct = default) =>
        store.WriteAsync(user, async w =>
        {
            if (amount <= Money.Zero) throw new NobetciException("Tutar sıfırdan büyük olmalı.");
            var order = await FindAsync(w, siteId, orderId, ct).ConfigureAwait(false);
            if (order.State is OrderState.Cancelled or OrderState.Verified) throw new NobetciException("Kapanmış işe teklif girilemez.");
            if (!await w.Db.Vendors.AnyAsync(v => v.Id == vendorId && v.SiteId == siteId && v.Active, ct).ConfigureAwait(false)) throw new NobetciException("Usta bulunamadı.");
            var quote = new Quote { SiteId = siteId, WorkOrderId = order.Id, VendorId = vendorId, Amount = amount, Note = Plain(note, 200), EnteredBy = user, CreatedAtUtc = w.Now };
            w.Db.Quotes.Add(quote);
            await w.Db.SaveChangesAsync(ct).ConfigureAwait(false);
            await w.AuditAsync("quote.added", new { quote = quote.Id, order = order.Id, vendor = vendorId, kurus = amount.Kurus }, ct).ConfigureAwait(false);
            return quote.Id;
        }, ct);

    /// <summary>Marks orders that missed a deadline, once each. Returns how many were new.</summary>
    public Task<int> MarkBreachesAsync(CancellationToken ct = default) =>
        store.WriteAsync("sistem", async w =>
        {
            var late = await w.Db.Orders.Where(o => o.BreachedAtUtc == null &&
                    ((o.State == OrderState.Open && o.AssignDueUtc < w.Now) ||
                     ((o.State == OrderState.Open || o.State == OrderState.Assigned || o.State == OrderState.InProgress) && o.CompleteDueUtc < w.Now)))
                .ToListAsync(ct).ConfigureAwait(false);
            foreach (var o in late)
            {
                o.BreachedAtUtc = w.Now;
                await w.AuditAsync("order.late", new { order = o.Id, o.State }, ct).ConfigureAwait(false);
            }
            return late.Count;
        }, ct);

    /// <summary>What someone holding a tracking code may see: the state, and nothing about any person or flat.</summary>
    public async Task<TrackingView?> TrackAsync(string code, CancellationToken ct = default)
    {
        if (code.Length != 10 || code.Any(c => !CodeAlphabet.Contains(c, StringComparison.Ordinal))) return null;
        await using var db = store.Read();
        var m = await db.Messages.AsNoTracking().SingleOrDefaultAsync(x => x.TrackingCode == code, ct).ConfigureAwait(false);
        if (m is null) return null;
        var o = m.WorkOrderId is { } id ? await db.Orders.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false) : null;
        return new TrackingView(o is null ? "İnceleniyor" : Labels.Of(o.State), o is null ? "" : Labels.Of(o.Category), m.ReceivedAtUtc, o?.Priority == Priority.Emergency);
    }

    /// <summary>The earlier deadline stays: raising the priority must never give more time.</summary>
    private static void Raise(WorkOrder order, Priority priority, DateTimeOffset since)
    {
        var (assign, complete) = Deadlines.For(priority, since);
        order.Priority = priority;
        order.AssignDueUtc = assign < order.AssignDueUtc ? assign : order.AssignDueUtc;
        order.CompleteDueUtc = complete < order.CompleteDueUtc ? complete : order.CompleteDueUtc;
    }

    private static async Task<WorkOrder> FindAsync(WriteScope w, int siteId, int orderId, CancellationToken ct) =>
        await w.Db.Orders.SingleOrDefaultAsync(o => o.Id == orderId && o.SiteId == siteId, ct).ConfigureAwait(false) ?? throw new NobetciException("İş emri bulunamadı.");

    private static WorkOrder NewOrder(int siteId, TriageDecision d, DateTimeOffset now)
    {
        var (assign, complete) = Deadlines.For(d.Priority, now);
        return new WorkOrder
        {
            SiteId = siteId, Title = Plain(d.Title, Limits.TitleChars), Category = d.Category, Priority = d.Priority, Location = Plain(d.Location, 80),
            State = OrderState.Open, CreatedAtUtc = now, AssignDueUtc = assign, CompleteDueUtc = complete, DecidedBy = d.DecidedBy,
        };
    }

    public static string Where(Place place, Unit unit)
    {
        ArgumentNullException.ThrowIfNull(place);
        ArgumentNullException.ThrowIfNull(unit);
        var full = place with { Block = place.Block ?? (unit.Block.Length > 0 ? unit.Block : null) };
        return place.Area is null && place.Floor is null ? "Daire " + unit.Code : full.ToString();
    }

    public static bool IsRuleTitle(string title) => Enum.GetValues<EmergencyKind>().Any(k => EmergencyTitle(k) == title);

    internal static string EmergencyTitle(EmergencyKind k) => k switch
    {
        EmergencyKind.Gas => "ACİL: gaz kokusu ya da kaçağı", EmergencyKind.Fire => "ACİL: yangın ya da duman", EmergencyKind.TrappedInElevator => "ACİL: asansörde kalan var",
        EmergencyKind.Flood => "ACİL: su baskını ya da patlak boru", EmergencyKind.Electric => "ACİL: elektrik tehlikesi", EmergencyKind.Structure => "ACİL: yapısal tehlike",
        EmergencyKind.Medical => "ACİL: sağlık durumu", _ => "ACİL: güvenlik olayı",
    };

    /// <summary>One line of visible text: no control, format or direction characters.</summary>
    public static string Plain(string? text, int max)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new System.Text.StringBuilder(Math.Min(text.Length, max));
        foreach (var c in text)
        {
            var space = char.IsWhiteSpace(c) || char.IsControl(c);
            if (!space && char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.PrivateUse) continue;
            if (space && (sb.Length == 0 || sb[^1] == ' ')) continue;
            sb.Append(space ? ' ' : c);
            if (sb.Length >= max) break;
        }
        if (sb.Length > 0 && char.IsHighSurrogate(sb[^1])) sb.Length--;
        return sb.ToString().Trim();
    }
}

public static class Labels
{
    private static readonly Dictionary<string, string> Actions = new(StringComparer.Ordinal)
    {
        ["login"] = "Giriş yaptı", ["login.failed"] = "Hatalı giriş denemesi",
        ["message.received"] = "Bildirim geldi", ["message.joined"] = "Bildirim işe eklendi", ["message.split"] = "Bildirim işten ayrıldı",
        ["order.opened"] = "İş açıldı", ["order.joined"] = "İki iş birleştirildi", ["order.corrected"] = "İş düzeltildi", ["order.assigned"] = "Usta atandı", ["order.moved"] = "İşin durumu değişti", ["order.late"] = "İş gecikti",
        ["quote.added"] = "Teklif girildi", ["expense.recorded"] = "Harcama yazıldı",
        ["proposal.created"] = "Öneri hazırlandı", ["proposal.approved"] = "Öneri onaylandı", ["proposal.executed"] = "Öneri uygulandı", ["proposal.rejected"] = "Öneri reddedildi", ["proposal.replaced"] = "Öneri yenilendi", ["proposal.stale"] = "Öneri geçersiz kaldı",
        ["bank.imported"] = "Ekstre yüklendi", ["bank.matched"] = "Banka hareketi eşleşti", ["bank.ignored"] = "Banka hareketi yok sayıldı", ["bank.undone"] = "Eşleşme geri alındı",
        ["dues.issued"] = "Borç yazıldı", ["payment.recorded"] = "Ödeme yazıldı", ["report.written"] = "Rapor yazıldı",
        ["site.created"] = "Site kuruldu", ["site.updated"] = "Site ayarı değişti", ["site.limits"] = "Harcama sınırı değişti", ["units.added"] = "Daireler eklendi", ["unit.code"] = "Yeni erişim kodu üretildi",
        ["vendor.added"] = "Usta eklendi", ["vendor.active"] = "Ustanın durumu değişti", ["person.added"] = "Kişi eklendi", ["person.erased"] = "Kişinin verisi silindi", ["data.purged"] = "Süresi dolan veri silindi", ["demo.seeded"] = "Uydurma site kuruldu",
    };

    /// <summary>What an entry of the audit trail says to a reader. The entry itself and the download keep the code.</summary>
    public static string OfAction(string action) => Actions.GetValueOrDefault(action, action);

    private static readonly Dictionary<string, string> Fields = new(StringComparer.Ordinal)
    {
        ["message"] = "bildirim", ["messages"] = "bildirim", ["unit"] = "daire", ["units"] = "daire", ["emergency"] = "acil", ["order"] = "iş", ["into"] = "eklendiği iş", ["category"] = "konu", ["priority"] = "öncelik",
        ["by"] = "karar veren", ["from"] = "önce", ["to"] = "sonra", ["before"] = "önce", ["after"] = "sonra", ["state"] = "durum", ["quote"] = "teklif", ["vendor"] = "usta", ["kurus"] = "tutar",
        ["proposal"] = "öneri", ["kind"] = "tür", ["hash"] = "özet", ["role"] = "görev", ["period"] = "dönem", ["duedate"] = "son ödeme", ["payment"] = "ödeme", ["date"] = "tarih", ["transaction"] = "hareket", ["transactions"] = "hareket",
        ["added"] = "yeni", ["there"] = "zaten vardı", ["matched"] = "eşleşen", ["suggested"] = "öneri", ["source"] = "metin", ["site"] = "site", ["fee"] = "aylık tazminat", ["limit"] = "tek onay sınırı", ["budget"] = "aylık bütçe",
        ["block"] = "blok", ["resident"] = "kişi", ["active"] = "kullanımda",
    };

    /// <summary>The data of an entry in words. What is hashed and what is downloaded stays as it was written.</summary>
    /// <param name="name">What a record is called ("unit" 14 is flat B-4), or null when it has no name.</param>
    public static string OfDetails(string json, Func<string, int, string?>? name = null)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            return Told(doc.RootElement, name);
        }
        catch (System.Text.Json.JsonException)
        {
            return json;
        }
    }

    private static string Told(System.Text.Json.JsonElement data, Func<string, int, string?>? name) => data.ValueKind != System.Text.Json.JsonValueKind.Object ? data.ToString() : string.Join(", ", data.EnumerateObject()
        .Where(p => p.Value.ValueKind != System.Text.Json.JsonValueKind.Null).Select(p => (Key: p.Name.ToLowerInvariant(), p.Value)).Select(p => $"{Fields.GetValueOrDefault(p.Key, p.Key)}: {Told(p.Key, p.Value, name)}"));

    private static string Told(string key, System.Text.Json.JsonElement value, Func<string, int, string?>? name) => value.ValueKind switch
    {
        System.Text.Json.JsonValueKind.Object => "(" + Told(value, name) + ")",
        System.Text.Json.JsonValueKind.True => "evet",
        System.Text.Json.JsonValueKind.False => "hayır",
        System.Text.Json.JsonValueKind.Number when key is "unit" or "vendor" or "message" or "order" or "into" or "from" or "quote" or "proposal" or "payment" or "transaction" or "resident" or "site" => name?.Invoke(key, value.GetInt32()) ?? "#" + value,
        System.Text.Json.JsonValueKind.Number when key is "kurus" or "limit" or "budget" => new Money(value.GetInt64()).ToString(),
        System.Text.Json.JsonValueKind.Number when key is "fee" or "before" or "after" => "%" + (value.GetDecimal() * 100).ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("tr-TR")),
        System.Text.Json.JsonValueKind.String => Told(key, value.GetString()!),
        _ => value.ToString(),
    };

    private static string Told(string key, string value) => key switch
    {
        "hash" => value.Length > 12 ? value[..12] : value,
        "category" when Enum.TryParse<Category>(value, out var c) => Of(c),
        "priority" when Enum.TryParse<Priority>(value, out var p) => Of(p),
        "from" or "to" or "state" when Enum.TryParse<OrderState>(value, out var s) => Of(s),
        "kind" when Enum.TryParse<ProposalKind>(value, out var k) => Of(k),
        "emergency" when Enum.TryParse<EmergencyKind>(value, out var e) => OrderService.EmergencyTitle(e).Replace("ACİL: ", "", StringComparison.Ordinal),
        "role" => value == nameof(PanelRole.Manager) ? "yönetici" : "denetçi",
        "by" => value switch { "rule" => "kural", "person" => "kişi", "model" => "model", "classifier" => "sınıflandırıcı", "manager" => "yönetici", _ => value },
        "date" or "duedate" when DateOnly.TryParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) => d.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture),
        _ => value,
    };

    private static readonly Dictionary<string, string> Facts = new(StringComparer.Ordinal)
    {
        ["donem"] = "Dönem", ["tarih"] = "Sayıların tarihi", ["daire_sayisi"] = "Daire sayısı", ["tahakkuk"] = "Yazılan aidat", ["tahsilat"] = "Tahsilat", ["tahsilat_farki"] = "Tahsilatın geçen aya farkı",
        ["gider"] = "Harcama", ["gider_farki"] = "Harcamanın geçen aya farkı", ["ay_sonucu"] = "Tahsilat ile harcama farkı", ["butce"] = "Aylık bütçe", ["butce_durumu"] = "Bütçeye göre",
        ["geciken_daire"] = "Borcu geciken daire", ["geciken_tutar"] = "Gecikmiş borç, tazminat dahil", ["acilan_is"] = "Açılan iş", ["biten_is"] = "Tamamlanan iş", ["acik_is"] = "Hâlâ açık iş",
        ["acil_is"] = "Acil iş", ["geciken_is"] = "Süresi aşılan iş", ["en_cok_konu"] = "En çok bildirim alan konu", ["en_cok_konu_sayisi"] = "O konudaki iş",
    };

    public static string OfFact(string key) => Facts.GetValueOrDefault(key, key);

    public static string Of(OrderState s) => s switch
    {
        OrderState.Open => "Açık", OrderState.Assigned => "Usta atandı", OrderState.InProgress => "Çalışılıyor", OrderState.Done => "Tamamlandı",
        OrderState.Verified => "Onaylandı", _ => "İptal",
    };

    public static string Of(Category c) => c switch
    {
        Category.Elevator => "Asansör", Category.Water => "Su ve tesisat", Category.Electric => "Elektrik", Category.Heating => "Isınma", Category.Cleaning => "Temizlik",
        Category.Security => "Güvenlik", Category.Parking => "Otopark", Category.Garden => "Bahçe ve havuz", Category.Noise => "Gürültü ve komşuluk", Category.Dues => "Aidat ve ödeme",
        _ => "Yönetim",
    };

    public static string Of(Priority p) => p switch { Priority.Emergency => "Acil", Priority.High => "Yüksek", Priority.Normal => "Normal", _ => "Düşük" };

    public static string Of(ProposalKind k) => k switch
    {
        ProposalKind.AssignVendor => "Usta atama", ProposalKind.Reminder => "Aidat hatırlatması", ProposalKind.Announcement => "Duyuru", ProposalKind.ChangeLimits => "Harcama sınırı", _ => "Harcama",
    };

    public static string Of(ProposalState s) => s switch
    {
        ProposalState.Pending => "Bekliyor", ProposalState.Executed => "Uygulandı", ProposalState.Rejected => "Reddedildi", _ => "Geçersiz kaldı",
    };

    public static string Of(TransactionState s) => s switch
    {
        TransactionState.Matched => "Eşleşti", TransactionState.Suggested => "Öneri", TransactionState.Ignored => "Aidat dışı", _ => "Eşleşmedi",
    };
}
