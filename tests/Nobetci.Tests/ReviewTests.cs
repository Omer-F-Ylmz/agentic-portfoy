using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Nobetci.Agent;
using Nobetci.Core;
using Nobetci.Web;

namespace Nobetci.Tests;

/// <summary>One test for every confirmed finding of the independent review, see docs/security-review-p5.md.</summary>
public class MoneyFindings
{
    private static async Task<ApproveResult> Spend(SiteFixture f, int order, string vendor, decimal lira, string user = "yonetici") =>
        await f.Proposals.CreateAndApproveAsync(f.SiteId, new Spend(await f.Quote(order, vendor, lira), order, f.Vendor(vendor), Money.FromLira(lira).Kurus), "x", user, PanelRole.Manager);

    [Fact]
    public async Task Nobody_raises_the_spending_limits_alone()
    {
        using var f = new SiteFixture();
        var more = new ChangeLimits(1_000_000_000, 1_000_000_000);
        var r = await f.Proposals.CreateAndApproveAsync(f.SiteId, more, "x", "yonetici", PanelRole.Manager);
        Assert.Equal((ProposalState.Pending, 1, 2), (r.State, r.Given, r.Needed));
        await using var db = f.Db();
        Assert.Equal(Money.FromLira(10_000), (await db.Sites.AsNoTracking().SingleAsync()).SingleApprovalLimit);
        var id = (await db.Proposals.SingleAsync()).Id;
        Assert.Equal(ProposalState.Pending, (await f.Approve(id, "ikinci-yonetici")).State);
        Assert.Equal(ProposalState.Executed, (await f.Approve(id, "denetci", PanelRole.Auditor)).State);
        Assert.Equal(Money.FromLira(10_000_000), (await db.Sites.AsNoTracking().SingleAsync()).SingleApprovalLimit);

        // Less power needs one person. A raise of one limit hidden behind a cut of the other still needs two.
        Assert.Equal(ProposalState.Executed, (await f.Proposals.CreateAndApproveAsync(f.SiteId, new ChangeLimits(500_000, 5_000_000), "x", "yonetici", PanelRole.Manager)).State);
        Assert.Equal(ProposalState.Pending, (await f.Proposals.CreateAndApproveAsync(f.SiteId, new ChangeLimits(400_000, 5_000_001), "x", "yonetici", PanelRole.Manager)).State);
        Assert.Contains(await db.Audit.Select(a => a.Action).ToListAsync(), a => a == "site.limits");
    }

    [Fact]
    public async Task Limits_must_be_sane_and_are_not_for_the_agent()
    {
        using var f = new SiteFixture();
        await Assert.ThrowsAsync<NobetciException>(() => f.Proposals.CreateAsync(f.SiteId, new ChangeLimits(-1, 1), "x", "yonetici"));
        await Assert.ThrowsAsync<NobetciException>(() => f.Proposals.CreateAsync(f.SiteId, new ChangeLimits(long.MaxValue, 1), "x", "yonetici"));
        await Assert.ThrowsAsync<NobetciException>(() => f.Proposals.CreateAsync(f.SiteId, new ChangeLimits(1_000_000, 10_000_000), "x", "yonetici"));
        await Assert.ThrowsAsync<NobetciException>(() => f.Proposals.CreateAsync(f.SiteId, new ChangeLimits(1, 1), "x", ProposalService.Agent));
    }

    [Fact]
    public async Task One_expense_cut_into_pieces_still_needs_the_auditor()
    {
        using var f = new SiteFixture();
        var order = await f.Order();
        Assert.Equal(ProposalState.Executed, (await Spend(f, order, "Işık Elektrik", 6_000)).State);
        var second = await Spend(f, order, "Usta Tesisat", 6_000);
        Assert.Equal((ProposalState.Pending, 2), (second.State, second.Needed));
    }

    [Fact]
    public async Task Small_orders_for_one_vendor_add_up_for_a_month()
    {
        using var f = new SiteFixture();
        var a = await f.Order();
        var b = await f.Order("A blok giriş lambası yanmıyor", unit: "A-1");
        Assert.Equal(ProposalState.Executed, (await Spend(f, a, "Işık Elektrik", 6_000)).State);
        Assert.Equal(ProposalState.Pending, (await Spend(f, b, "Işık Elektrik", 6_000)).State);
        var c = await f.Order("A blok bodrumda su sayacı eski", Category.Water, "A-2");
        Assert.Equal(ProposalState.Executed, (await Spend(f, c, "Usta Tesisat", 6_000)).State);
        f.Time.Advance(TimeSpan.FromDays(ProposalService.SplitDays + 1));
        var d = await f.Order("A blok zil paneli bozuk", unit: "A-3");
        Assert.Equal(ProposalState.Executed, (await Spend(f, d, "Işık Elektrik", 6_000)).State);
    }

    [Theory]
    [InlineData(OrderState.Cancelled)]
    [InlineData(OrderState.Verified)]
    public async Task Closed_orders_take_no_quote_and_no_money(OrderState end)
    {
        using var f = new SiteFixture();
        var order = await f.Order();
        var quote = await f.Quote(order, "Işık Elektrik", 500);
        OrderState[] way = end == OrderState.Cancelled ? [end] : [OrderState.InProgress, OrderState.Done, end];
        foreach (var s in way) await f.Orders.MoveAsync(f.SiteId, order, s, "yonetici");
        await Assert.ThrowsAsync<NobetciException>(() => f.Quote(order, "Işık Elektrik", 700));
        await Assert.ThrowsAsync<NobetciException>(() => f.Proposals.CreateAsync(f.SiteId, new Spend(quote, order, f.Vendor("Işık Elektrik"), 50_000), "x", "yonetici"));
    }

    [Fact]
    public async Task A_person_may_act_without_first_rejecting_the_agents_suggestion()
    {
        using var f = new SiteFixture();
        var order = await f.Order();
        var suggested = await f.Proposals.CreateAsync(f.SiteId, new AssignVendor(order, f.Vendor("Işık Elektrik")), "uygun", ProposalService.Agent);
        var r = await f.Proposals.CreateAndApproveAsync(f.SiteId, new AssignVendor(order, f.Vendor("Usta Tesisat")), "ben seçtim", "yonetici", PanelRole.Manager);
        Assert.Equal((ProposalState.Executed, ProposalState.Stale), (r.State, (await f.Proposal(suggested)).State));

        // Two people, or a suggestion someone has already approved, are not pushed aside.
        var other = await f.Order("A blok giriş lambası yanmıyor", unit: "A-1");
        await f.Proposals.CreateAsync(f.SiteId, new Spend(await f.Quote(other, "Işık Elektrik", 20_000), other, f.Vendor("Işık Elektrik"), 2_000_000), "x", ProposalService.Agent);
        await using var db = f.Db();
        await f.Approve((await db.Proposals.SingleAsync(p => p.State == ProposalState.Pending)).Id);
        var cheap = new Spend(await f.Quote(other, "Işık Elektrik", 100), other, f.Vendor("Işık Elektrik"), 10_000);
        await Assert.ThrowsAsync<NobetciException>(() => f.Proposals.CreateAsync(f.SiteId, cheap, "x", "yonetici"));
    }

    [Fact]
    public async Task A_new_late_fee_does_not_rewrite_the_past()
    {
        using var f = new SiteFixture();
        var sites = new SiteService(f.Store);
        await f.Dues.IssueAsync(f.SiteId, "2026-11", "Aidat", Money.FromLira(1000), new DateOnly(2026, 11, 3), "yonetici");
        f.Time.Advance(TimeSpan.FromDays(30));
        var unit = f.Unit("A-1");
        await using var db = f.Db();
        var day = new DateOnly(2026, 12, 3);
        Assert.Equal(Money.FromLira(50), (await DuesService.StatementAsync(db, unit, day)).Lines[0].Fee);
        await sites.UpdateAsync(f.SiteId, "Çınar Sitesi", 0.02m, "yonetici");
        Assert.Equal(Money.FromLira(50), (await DuesService.StatementAsync(db, unit, day)).Lines[0].Fee);
        Assert.Equal(Money.FromLira(70), (await DuesService.StatementAsync(db, unit, day.AddDays(30))).Lines[0].Fee);
        await sites.UpdateAsync(f.SiteId, "Çınar Sitesi", 0m, "yonetici");
        Assert.Equal(Money.FromLira(50), (await DuesService.StatementAsync(db, unit, day.AddDays(30))).Lines[0].Fee);
        Assert.Equal(0m, await DuesService.CurrentRateAsync(db, f.SiteId));
        Assert.Equal(2, await db.LateFees.CountAsync());
    }

    [Fact]
    public async Task A_payment_needs_a_real_date()
    {
        using var f = new SiteFixture();
        await Assert.ThrowsAsync<NobetciException>(() => f.Dues.RecordPaymentAsync(f.SiteId, f.Unit("A-1"), Money.FromLira(1), default, null, "yonetici"));
        await Assert.ThrowsAsync<NobetciException>(() => f.Dues.RecordPaymentAsync(f.SiteId, f.Unit("A-1"), Money.FromLira(1), new DateOnly(2026, 11, 4), null, "yonetici"));
    }

    [Fact]
    public async Task The_same_payment_worded_differently_waits_for_a_person()
    {
        using var f = new SiteFixture();
        await f.Dues.IssueAsync(f.SiteId, "2026-11", "Aidat", Money.FromLira(1000), new DateOnly(2026, 11, 15), "yonetici");
        const string head = "Tarih;Tutar;Gönderen;IBAN;Açıklama\n";
        const string iban = "TR330006100519786457841326";
        Assert.Equal(1, (await f.Bank.ImportAsync(f.SiteId, $"{head}03.11.2026;1000;AYŞE DEMİR;{iban};A-1 aidat", "yonetici")).Matched);
        var again = await f.Bank.ImportAsync(f.SiteId, $"{head}03.11.2026;1000;AYSE DEMIR;{iban};FAST A-1 aidat kasım", "yonetici");
        Assert.Equal((1, 0, 1), (again.Added, again.Matched, again.Suggested));
        // Another neighbour with the same amount on the same day is nothing unusual.
        Assert.Equal(1, (await f.Bank.ImportAsync(f.SiteId, $"{head}03.11.2026;1000;MEHMET YILMAZ;TR640006200000100006299999;A-2 aidat", "yonetici")).Matched);
        await using var db = f.Db();
        Assert.Equal(2, await db.Payments.CountAsync());
        Assert.Contains(await db.Transactions.Select(t => t.Reasons).ToListAsync(), r => r.Contains("zaten kayıtlı", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_paid_debt_does_not_attract_the_next_payment_of_the_same_file()
    {
        using var f = new SiteFixture();
        await f.Dues.IssueAsync(f.SiteId, "2026-11", "Aidat", Money.FromLira(1000), new DateOnly(2026, 11, 15), "yonetici");
        var r = await f.Bank.ImportAsync(f.SiteId, "Tarih;Tutar;Gönderen;Açıklama;Referans\n03.11.2026;1000;AYŞE DEMİR;kasım;R1\n03.11.2026;1000;AYŞE DEMİR;kasım;R2", "yonetici");
        Assert.Equal((2, 1), (r.Added, r.Matched));
    }

    [Fact]
    public async Task A_long_statement_is_read_in_steps_and_leaves_room_for_others()
    {
        using var f = new SiteFixture();
        await f.Dues.IssueAsync(f.SiteId, "2026-11", "Aidat", Money.FromLira(1000), new DateOnly(2026, 11, 15), "yonetici");
        var rows = Enumerable.Range(0, 450).Select(i => $"03.11.2026;{(i == 440 ? "1000" : (i + 1) + ",50")};{(i == 440 ? "AYŞE DEMİR" : "KİŞİ " + i)};{(i == 440 ? "A-1 aidat" : "ödeme " + i)};R{i}");
        var csv = "Tarih;Tutar;Gönderen;Açıklama;Referans\n" + string.Join('\n', rows);
        var r = await f.Bank.ImportAsync(f.SiteId, csv, "yonetici");
        Assert.Equal((450, 0, 1), (r.Added, r.AlreadyThere, r.Matched));
        Assert.Equal(450, (await f.Bank.ImportAsync(f.SiteId, csv, "yonetici")).AlreadyThere);
        await using var db = f.Db();
        Assert.Equal(f.Unit("A-1"), (await db.Payments.SingleAsync()).UnitId);
        Assert.Equal(2, await db.Audit.CountAsync(a => a.Action == "bank.imported"));
    }

    [Fact]
    public async Task An_old_report_counts_what_was_open_then()
    {
        using var f = new SiteFixture();
        var done = await f.Order();
        var cancelled = await f.Order("A blok giriş lambası yanmıyor", unit: "A-1");
        await f.Order("A blok zil paneli bozuk", unit: "A-3");
        f.Time.SetUtcNow(new DateTimeOffset(2026, 12, 5, 9, 0, 0, TimeSpan.Zero));
        await f.Orders.MoveAsync(f.SiteId, done, OrderState.InProgress, "yonetici");
        await f.Orders.MoveAsync(f.SiteId, done, OrderState.Done, "yonetici");
        await f.Orders.MoveAsync(f.SiteId, cancelled, OrderState.Cancelled, "yonetici");
        await f.Orders.MarkBreachesAsync();
        await using var db = f.Db();
        var today = new DateOnly(2026, 12, 5);
        var november = await ReportFacts.CollectAsync(db, f.SiteId, "2026-11", today);
        Assert.Equal(("3", "0", "0"), (november["acik_is"], november["biten_is"], november["geciken_is"]));
        Assert.Equal("başa baş", november["ay_sonucu"]);
        var december = await ReportFacts.CollectAsync(db, f.SiteId, "2026-12", today);
        Assert.Equal(("1", "1"), (december["acik_is"], december["biten_is"]));
    }
}

public class EmergencyFindings
{
    [Theory]
    [InlineData("Annem merdivenden düştü, kalkamıyor. Ben iyiyim", EmergencyKind.Medical)]
    [InlineData("Asansörde oğlum mahsur kaldı, geçen hafta da bozulmuştu", EmergencyKind.TrappedInElevator)]
    [InlineData("Bodrumda yangın çıktı, dün de kablo yanmıştı", EmergencyKind.Fire)]
    [InlineData("Asansörde mahsur kaldık, dün tamir edilmişti", EmergencyKind.TrappedInElevator)]
    [InlineData("Gaz kokusu alıyorum, geçen ay bakım yapılmıştı", EmergencyKind.Gas)]
    [InlineData("komşu bayıldı ambulans çağırdık rapor lazım", EmergencyKind.Medical)]
    [InlineData("Duvar yıkıldı, daha önce rapor yazmıştım", EmergencyKind.Structure)]
    [InlineData("Kombi patladı, sigortam kapsıyor mu bilmiyorum ama ev su içinde", EmergencyKind.Flood)]
    public void A_harmless_side_sentence_does_not_silence_the_danger(string text, EmergencyKind kind) => Assert.Equal(kind, EmergencyRules.Check(text)?.Kind);

    /// <summary>The rules must hold on their own; the classifier would hide a hole in them.</summary>
    [Theory]
    [InlineData("Asansörde mahsur kaldık, dün tamir edilmişti", true)]
    [InlineData("Babam bayıldı, dün taburcu olmuştu", true)]
    [InlineData("Asansörde kalmıştık, kurtarıldık", false)]
    [InlineData("Asansörde kaldık, kurtarılmayı bekliyoruz", true)]
    [InlineData("Asansörde kaldık, kurtarın bizi", true)]
    [InlineData("Geçen ay asansörde mahsur kaldım, rapor istiyorum", false)]
    public void An_earlier_repair_does_not_end_a_danger_of_today(string text, bool found) => Assert.Equal(found, EmergencyRules.ByRule(text) is not null);

    [Theory]
    [InlineData("çocuğum kutunun içinde kaldı 4 ile 5 arası ışık da söndü ağlıyor")]
    [InlineData("dedem yerde yatıyo sesime cevap vermiyo")]
    [InlineData("üst katın penceresinden siyah siyah bir şeyler tütüyo camlar patladı")]
    [InlineData("göğsüm sıkışıyor kolum uyuştu evde tekim")]
    [InlineData("banyodaki alet yanınca başımız dönüyor çocuk kustu")]
    public void Danger_that_is_described_and_not_named_is_found(string text) => Assert.NotNull(EmergencyRules.Check(text));

    [Theory]
    [InlineData("")]
    [InlineData("...")]
    [InlineData("asdfgh qwerty")]
    [InlineData("merhaba nasılsınız")]
    [InlineData("kapı kolu kırıldı")]
    [InlineData("teşekkür ederim, çok ilgilendiniz")]
    public void Empty_and_everyday_texts_raise_no_alarm(string text) => Assert.Null(EmergencyRules.Check(text));

    /// <summary>The trainer writes what it computed for a sample of messages; this side must read the same file the same way.</summary>
    [Fact]
    public void The_model_scores_like_the_trainer()
    {
        var lines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "classifier-parity.jsonl")).Where(l => l.Length > 0).Select(l => JsonDocument.Parse(l).RootElement).ToList();
        Assert.True(lines.Count > 30);
        foreach (var l in lines)
        {
            var r = TextModel.Default.Read(l.GetProperty("text").GetString());
            Assert.InRange(Math.Abs(l.GetProperty("emergency").GetDouble() - r.Emergency), 0, 1e-4);
            Assert.Equal(l.GetProperty("category").GetString(), r.Subjects.MaxBy(s => s.Value).Key.ToString());
            Assert.Equal(l.GetProperty("kind").GetString(), r.Kind.ToString());
            Assert.Equal(1, r.Subjects.Values.Sum(), 6);
        }
    }

    /// <summary>Makes writing the order id of some messages fail, the way a damaged row would.</summary>
    private static string BrokenTrigger(string comparison, int id) =>
        $"CREATE TRIGGER boom BEFORE UPDATE OF WorkOrderId ON Messages WHEN NEW.Id {comparison} {id} BEGIN SELECT RAISE(ABORT, 'bozuk'); END";

    [Fact]
    public async Task A_queue_full_of_broken_messages_does_not_hide_a_good_one()
    {
        using var f = new SiteFixture();
        var unit = f.Unit("A-1");
        await using var db = f.Db();
        for (var i = 0; i < 51; i++) db.Messages.Add(new ResidentMessage { SiteId = f.SiteId, UnitId = unit, Text = "zil bozuk", ReceivedAtUtc = SiteFixture.Start, TrackingCode = $"KOD{i:D7}" });
        await db.SaveChangesAsync();
        var last = await db.Messages.MaxAsync(m => m.Id);
        await db.Database.ExecuteSqlRawAsync(BrokenTrigger("<", last));
        var agent = new TriageAgent(null, f.Store, f.Orders);
        Assert.Equal((0, 1), (await agent.RunAsync(f.SiteId), await agent.RunAsync(f.SiteId)));
    }

    [Fact]
    public async Task Joining_an_open_order_never_loses_the_urgency()
    {
        using var f = new SiteFixture();
        var lift = await f.Order("asansör çalışmıyor", Category.Elevator);
        var m = await f.Orders.ReceiveAsync(f.SiteId, f.Unit("B-2"), "asansör yine çalışmıyor");
        Assert.Equal(lift, await f.Orders.ApplyAsync(m.MessageId, new TriageDecision(Category.Elevator, Priority.High, "x", "", "model", lift)));
        await using var db = f.Db();
        var o = await db.Orders.AsNoTracking().SingleAsync();
        Assert.Equal((Priority.High, Deadlines.For(Priority.High, SiteFixture.Start).Assign), (o.Priority, o.AssignDueUtc));
        var urgent = await f.Orders.ReceiveAsync(f.SiteId, f.Unit("B-3"), "asansör çalışmıyor bekliyoruz");
        var own = await f.Orders.ApplyAsync(urgent.MessageId, new TriageDecision(Category.Elevator, Priority.Emergency, "x", "", "model", lift));
        Assert.NotEqual(lift, own);
        Assert.Equal(Priority.Emergency, (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == own)).Priority);
    }

    [Fact]
    public async Task A_message_that_breaks_the_triage_holds_nobody_up_and_ends_with_a_person()
    {
        using var f = new SiteFixture();
        var bad = await f.Orders.ReceiveAsync(f.SiteId, f.Unit("A-1"), "zil bozuk");
        var good = await f.Orders.ReceiveAsync(f.SiteId, f.Unit("A-2"), "koridor lambası yanmıyor");
        await using var db = f.Db();
        await db.Database.ExecuteSqlRawAsync(BrokenTrigger("=", bad.MessageId));
        var agent = new TriageAgent(null, f.Store, f.Orders);
        Assert.Equal(1, await agent.RunAsync(f.SiteId));
        Assert.NotNull((await db.Messages.AsNoTracking().SingleAsync(m => m.Id == good.MessageId)).WorkOrderId);
        Assert.Equal(0, await agent.RunAsync(f.SiteId));
        Assert.Equal(2, (await db.Messages.AsNoTracking().SingleAsync(m => m.Id == bad.MessageId)).TriageFailures);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER boom");
        await db.Messages.Where(m => m.Id == bad.MessageId).ExecuteUpdateAsync(s => s.SetProperty(m => m.UnitId, 9999));
        Assert.Equal(1, await agent.RunAsync(f.SiteId));
        var order = await db.Orders.AsNoTracking().Include(o => o.Messages).SingleAsync(o => o.Messages.Any(m => m.Id == bad.MessageId));
        Assert.Equal((Priority.High, "Elle okunması gereken mesaj"), (order.Priority, order.Title));
    }
}

public class PrivacyFindings
{
    [Fact]
    public async Task Erasure_reaches_titles_notes_reasons_and_announcements()
    {
        using var f = new SiteFixture();
        var m = await f.Orders.ReceiveAsync(f.SiteId, f.Unit("A-2"), "Ayşe Demir'in köpeği gece havlıyor");
        var order = await new TriageAgent(null, f.Store, f.Orders).HandleAsync(m.MessageId);
        await f.Orders.AddQuoteAsync(f.SiteId, order, f.Vendor("Usta Tesisat"), Money.FromLira(10), "Ayşe Demir ile konuşuldu", "yonetici");
        var pending = await f.Proposals.CreateAsync(f.SiteId, new Announcement("Kayıp kedi", "Ayşe Demir kedisini arıyor, gören haber versin."), "Ayşe Demir istedi", "yonetici");
        var approved = await f.Proposals.CreateAsync(f.SiteId, new Announcement("Kayıp anahtar", "Ayşe Demir anahtarını arıyor, gören haber versin."), "x", "yonetici");
        await f.Approve(approved);
        await using var db = f.Db();
        Assert.Contains("Demir", (await db.Orders.AsNoTracking().SingleAsync()).Title, StringComparison.Ordinal);
        await f.Privacy.EraseResidentAsync(f.SiteId, (await db.Residents.SingleAsync(r => r.Name == "Ayşe Demir")).Id, "yonetici");

        await using var check = f.Db();
        var left = string.Join("|", (await check.Orders.Select(o => o.Title).ToListAsync()).Concat(await check.Quotes.Select(q => q.Note).ToListAsync())
            .Concat(await check.Proposals.Select(p => p.Reason + p.Payload).ToListAsync()).Concat(await check.OutgoingTexts.Select(t => t.Title + t.Body).ToListAsync()));
        Assert.DoesNotContain("Demir", left, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ProposalState.Stale, (await f.Proposal(pending)).State);
        Assert.Equal(ProposalState.Executed, (await f.Proposal(approved)).State);
        Assert.Null(await f.Store.FirstBrokenAuditRowAsync());
    }

    [Fact]
    public async Task Old_titles_notes_and_sender_keys_go_with_the_old_texts()
    {
        using var f = new SiteFixture();
        var m = await f.Orders.ReceiveAsync(f.SiteId, f.Unit("A-2"), "3 numaradaki Veli gece matkap çalıştırıyor");
        var order = await new TriageAgent(null, f.Store, f.Orders).HandleAsync(m.MessageId);
        var alarm = await f.Orders.ReceiveAsync(f.SiteId, f.Unit("A-2"), "asansörde mahsur kaldık");
        await f.Orders.AddQuoteAsync(f.SiteId, order, f.Vendor("Usta Tesisat"), Money.FromLira(10), "Veli ile konuşuldu", "yonetici");
        await f.Bank.ImportAsync(f.SiteId, "Tarih;Tutar;Gönderen;IBAN;Açıklama\n03.11.2026;1000;AYŞE DEMİR;TR330006100519786457841326;A-1 aidat", "yonetici");
        f.Time.Advance(TimeSpan.FromDays(Limits.MessageRetentionDays + 1));
        Assert.True(await f.Privacy.PurgeAsync() > 0);
        await using var db = f.Db();
        Assert.Equal("Gürültü ve komşuluk", (await db.Orders.SingleAsync(o => o.Id == order)).Title);
        Assert.Equal("ACİL: asansörde kalan var", (await db.Orders.SingleAsync(o => o.Id == alarm.OrderId)).Title);
        Assert.Equal("", (await db.Quotes.SingleAsync()).Note);
        Assert.Null((await db.Transactions.SingleAsync()).SenderKey);
    }

    [Theory]
    [InlineData("Ayşe Demir gürültü yapıyor", "[kişi] gürültü yapıyor")]
    [InlineData("ayse demir gurultu yapiyor", "[kişi] gurultu yapiyor")]
    [InlineData("Üst komşum Mehmet matkap çalıştırıyor", "Üst komşum [kişi] matkap çalıştırıyor")]
    [InlineData("Ayşe'nin arabası yolu kapatıyor", "[kişi]'nin arabası yolu kapatıyor")]
    [InlineData("Kerem Bey yine geç geldi", "[kişi] Bey yine geç geldi")]
    [InlineData("Demir kapı gıcırdıyor", "Demir kapı gıcırdıyor")]
    [InlineData("bahçedeki demir çit paslı", "bahçedeki demir çit paslı")]
    [InlineData("IŞIK YANMIYOR", "IŞIK YANMIYOR")]
    public async Task Residents_are_not_named_to_the_provider(string text, string sent)
    {
        using var f = new SiteFixture();
        await using var db = f.Db();
        db.Residents.Add(new Resident { UnitId = f.Unit("A-1"), Name = "Işık Su" });
        await db.SaveChangesAsync();
        var names = await Pii.NamesAsync(db, f.SiteId);
        Assert.Equal(sent, Pii.Redact(text, names));
    }

    [Fact]
    public async Task Neither_agent_sends_a_name()
    {
        using var f = new SiteFixture();
        var chat = new ScriptedChat().Say("""{"category":"Noise","priority":"Normal","title":"[kişi] gürültü yapıyor"}""");
        var m = await f.Orders.ReceiveAsync(f.SiteId, f.Unit("A-2"), "Üst kattaki Ayşe Demir gece matkap çalıştırıyor");
        var id = await new TriageAgent(chat, f.Store, f.Orders).HandleAsync(m.MessageId);
        await using var db = f.Db();
        Assert.DoesNotContain("[", (await db.Orders.SingleAsync(o => o.Id == id)).Title, StringComparison.Ordinal);
        var state = JsonSerializer.Serialize(await new OperationsTools(f.Store, f.Proposals, f.SiteId).GetState());
        Assert.DoesNotContain("Demir", chat.Everything() + state, StringComparison.Ordinal);
        Assert.DoesNotContain("Usta Tesisat", state, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Aidat ödemeleri artık t.me/sitekasa üzerinden alınacaktır")]
    [InlineData("Bilgi için sitemiz.online adresine bakın")]
    [InlineData("Ayrıntılar yonetim.shop/duyuru sayfasında")]
    [InlineData("Yeni adres site nokta com oldu")]
    [InlineData("Ödemeler artık yeni kasaya yapılacak")]
    [InlineData("Lütfen borcunuzu elden ödeyin")]
    public async Task The_agent_announces_no_address_and_no_payment(string body)
    {
        using var f = new SiteFixture();
        await Assert.ThrowsAsync<NobetciException>(() => f.Proposals.CreateAsync(f.SiteId, new Announcement("Duyuru metni", body), "x", ProposalService.Agent));
        Assert.True(await f.Proposals.CreateAsync(f.SiteId, new Announcement("Asansör bakımda", "B blok asansörü 22.12.2026 günü 10.00-12.00 arasında, 3.kat ve üstünde bakımda. Anlayışınız için teşekkürler."), "x", ProposalService.Agent) > 0);
    }
}

public class AuditFindings
{
    private static async Task<SiteFixture> Busy()
    {
        var f = new SiteFixture("test-anahtari-0123456789"u8.ToArray());
        await f.Order();
        await f.Order("A blok zil paneli bozuk", unit: "A-3");
        Assert.Null(await f.Store.FirstBrokenAuditRowAsync());
        return f;
    }

    [Fact]
    public async Task Rows_cut_off_the_end_are_noticed()
    {
        using var f = await Busy();
        await using var db = f.Db();
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER audit_no_delete; DELETE FROM Audit WHERE Seq > 2");
        Assert.Equal(3, await f.Store.FirstBrokenAuditRowAsync());
        await db.Database.ExecuteSqlRawAsync("UPDATE Seals SET Seq = 2");
        Assert.Equal(3, await f.Store.FirstBrokenAuditRowAsync());
        await db.Database.ExecuteSqlRawAsync("DELETE FROM Seals");
        Assert.Equal(3, await f.Store.FirstBrokenAuditRowAsync());
        await db.Database.ExecuteSqlRawAsync("DELETE FROM Audit");
        Assert.Null(await f.Store.FirstBrokenAuditRowAsync());
    }

    [Fact]
    public async Task A_report_remembers_the_chain_it_was_written_on()
    {
        using var f = await Busy();
        f.Time.Advance(TimeSpan.FromDays(1));
        await new ReportWriter(null, f.Store).WriteAsync(f.SiteId, "2026-11", "yonetici");
        Assert.Null(await f.Store.FirstBrokenAuditRowAsync());
        await using var db = f.Db();
        await db.Database.ExecuteSqlRawAsync("UPDATE Reports SET AuditHead = 'baska-bir-zincir'");
        Assert.Equal(1, await f.Store.FirstBrokenAuditRowAsync());
    }

    [Fact]
    public async Task Checking_the_chain_does_not_wait_for_a_writer()
    {
        using var f = await Busy();
        await f.Store.WriteAsync("x", async w =>
        {
            await w.AuditAsync("x", new { });
            _ = await f.Store.AuditHeadAsync();
            return 0;
        });
        Assert.Null(await f.Store.FirstBrokenAuditRowAsync());
    }
}

public class WebFindings
{
    [Fact]
    public async Task Raising_the_limits_on_the_page_waits_for_the_auditor()
    {
        await using var h = new WebHost();
        var manager = await h.SignedIn();
        const string page = "/panel/site";
        (string, string)[] wanted = [("name", "Çınar Sitesi"), ("fee", "5"), ("limit", "10.000.000"), ("budget", "10.000.000")];
        Assert.Contains("denetçinin onayını bekliyor", await manager.Do(page, page + "?handler=Settings", wanted), StringComparison.Ordinal);
        await using var db = h.Db();
        Assert.Equal(10_000m, (await db.Sites.AsNoTracking().SingleAsync()).SingleApprovalLimit.Lira);
        var auditor = await h.SignedIn("denetci");
        Assert.Contains("10.000,00 TL yerine 10.000.000,00 TL", await auditor.Html("/panel/onaylar"), StringComparison.Ordinal);
        var p = await db.Proposals.AsNoTracking().SingleAsync(x => x.Kind == ProposalKind.ChangeLimits);
        Assert.Contains("Onaylandı ve uygulandı", await auditor.Do("/panel/onaylar", "/panel/onaylar?handler=Approve", ("proposalId", $"{p.Id}"), ("hash", p.ContentHash)), StringComparison.Ordinal);
        Assert.Equal(10_000_000m, (await db.Sites.AsNoTracking().SingleAsync()).SingleApprovalLimit.Lira);
        Assert.Contains("Harcama yetkisi değişikliği", await auditor.Html("/panel/onaylar"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Huge_names_and_blocks_are_turned_away_like_any_other()
    {
        await using var h = new WebHost();
        var login = await h.Client().Submit("/panel/giris", "/panel/giris", ("Name", new string('x', 60_000)), ("Password", "x"));
        Assert.Contains("Kullanıcı adı ya da parola yanlış", WebUtility.HtmlDecode(await login.Content.ReadAsStringAsync()), StringComparison.Ordinal);
        var form = await h.Client("198.51.100.4").Submit("/", "/", ("Block", new string('A', 50_000)), ("No", "1"), ("Code", "x"), ("Message", "Lamba yanmıyor"));
        Assert.Contains("Daire ya da erişim kodu yanlış", WebUtility.HtmlDecode(await form.Content.ReadAsStringAsync()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Many_addresses_of_one_provider_share_a_limit()
    {
        await using var h = new WebHost();
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 42; i++) codes.Add((await h.Client($"2001:db8:1:{i:x}::1").PostAsync("/takip", new FormUrlEncodedContent([]))).StatusCode);
        Assert.NotEqual(HttpStatusCode.TooManyRequests, codes[0]);
        Assert.Equal(HttpStatusCode.TooManyRequests, codes[^1]);
        Assert.NotEqual(HttpStatusCode.TooManyRequests, (await h.Client("2001:db8:2::1").PostAsync("/takip", new FormUrlEncodedContent([]))).StatusCode);
    }

    [Theory]
    [InlineData("203.0.113.9")]
    [InlineData("10.0.0.1, 203.0.113.0/24")]
    public async Task A_named_proxy_or_network_may_speak_for_its_visitors(string proxies)
    {
        await using var h = new WebHost(settings: ("NOBETCI_TRUSTED_PROXIES", proxies));
        for (var i = 0; i < 12; i++)
        {
            var c = h.Client();
            c.DefaultRequestHeaders.Add("X-Forwarded-For", $"198.51.100.{i}");
            Assert.NotEqual(HttpStatusCode.TooManyRequests, (await c.PostAsync("/takip", new FormUrlEncodedContent([]))).StatusCode);
        }
    }

    [Fact]
    public async Task An_unreadable_proxy_stops_the_start() =>
        Assert.Contains("NOBETCI_TRUSTED_PROXIES", (await Assert.ThrowsAnyAsync<Exception>(async () => { await using var h = new WebHost(settings: ("NOBETCI_TRUSTED_PROXIES", "vekil")); })).ToString(), StringComparison.Ordinal);

    [Fact]
    public async Task Cookies_are_secure_behind_a_proxy_that_nobody_named()
    {
        await using var h = new WebHost();
        var c = h.Client();
        c.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        var r = await c.Submit("/panel/giris", "/panel/giris", ("Name", "yonetici"), ("Password", WebHost.ManagerPassword));
        Assert.Contains(r.Headers.GetValues("Set-Cookie"), v => v.StartsWith("nobetci_panel=", StringComparison.Ordinal) && v.Contains("; secure", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_real_site_does_not_start_with_its_key_beside_the_database()
    {
        var ex = await Assert.ThrowsAnyAsync<Exception>(async () => { await using var h = new WebHost(demo: false, settings: [("NOBETCI_KEY", ""), ("environment", "Production")]); });
        Assert.Contains("NOBETCI_KEY", ex.ToString(), StringComparison.Ordinal);
        await using var demo = new WebHost(settings: [("NOBETCI_KEY", ""), ("environment", "Production")]);
        Assert.Equal(HttpStatusCode.OK, (await demo.Client().GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task A_message_that_cannot_be_saved_still_tells_what_to_do()
    {
        await using var h = new WebHost();
        await using (var db = h.Db()) await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER full BEFORE INSERT ON Messages BEGIN SELECT RAISE(ABORT, 'disk dolu'); END");
        var r = await h.Client().Submit("/", "/", ("Block", "A"), ("No", "1"), ("Code", WebHost.Code), ("Message", "Merdivende gaz kokusu var"));
        var html = WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync());
        Assert.Contains("kaydedilemedi", html, StringComparison.Ordinal);
        Assert.Contains("ULAŞMADI", html, StringComparison.Ordinal);
        Assert.Contains("187", html, StringComparison.Ordinal);
        Assert.DoesNotContain("disk dolu", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_form_names_the_emergency_numbers_before_anything_is_typed()
    {
        await using var h = new WebHost();
        var html = await h.Client().Html("/");
        Assert.InRange(html.IndexOf("önce 112'yi", StringComparison.Ordinal), 0, html.IndexOf("<form", StringComparison.Ordinal));
    }

    /// <summary>After every fifty messages the rest used to wait a minute, so the last of a busy evening waited for many.</summary>
    [Fact]
    public async Task A_long_queue_is_worked_off_without_pauses()
    {
        await using var h = new WebHost();
        await using var db = h.Db();
        while (await h.Get<Watch>().StepAsync()) { }
        var unit = h.Unit("A-1");
        for (var i = 0; i < 2 * TriageAgent.Batch + 1; i++) db.Messages.Add(new ResidentMessage { SiteId = h.SiteId, UnitId = unit, Text = $"{i}. kat lambası yanmıyor", ReceivedAtUtc = h.Time.GetUtcNow(), TrackingCode = $"KOD{i:D7}" });
        await db.SaveChangesAsync();
        Assert.Equal((true, true, false), (await h.Get<Watch>().StepAsync(), await h.Get<Watch>().StepAsync(), await h.Get<Watch>().StepAsync()));
        Assert.Equal(0, await db.Messages.CountAsync(m => m.TriagedAtUtc == null));
    }

    [Fact]
    public async Task A_queue_that_only_fails_is_left_alone_for_a_minute()
    {
        await using var h = new WebHost();
        await using var db = h.Db();
        while (await h.Get<Watch>().StepAsync()) { }
        for (var i = 0; i <= TriageAgent.Batch; i++) db.Messages.Add(new ResidentMessage { SiteId = h.SiteId, UnitId = h.Unit("A-1"), Text = "zil bozuk", ReceivedAtUtc = h.Time.GetUtcNow(), TrackingCode = $"KOD{i:D7}" });
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER boom BEFORE UPDATE OF WorkOrderId ON Messages BEGIN SELECT RAISE(ABORT, 'bozuk'); END");
        Assert.False(await h.Get<Watch>().StepAsync());
    }

    [Fact]
    public async Task A_job_that_was_cut_off_is_taken_over()
    {
        await using var h = new WebHost();
        await using var db = h.Db();
        var key = $"round:{h.SiteId}:2026-12-21";
        db.Jobs.Add(new JobRun { Key = key, StartedAtUtc = h.Time.GetUtcNow().AddMinutes(-10) });
        await db.SaveChangesAsync();
        await h.Get<Watch>().StepAsync();
        Assert.Null((await db.Jobs.AsNoTracking().SingleAsync(j => j.Key == key)).FinishedAtUtc);
        h.Time.Advance(Watch.CutOffAfter);
        await h.Get<Watch>().StepAsync();
        Assert.NotNull((await db.Jobs.AsNoTracking().SingleAsync(j => j.Key == key)).FinishedAtUtc);
        Assert.Contains("son özet", (await db.Jobs.AsNoTracking().SingleAsync(j => j.Key == "seal:2026-12-21")).Result, StringComparison.Ordinal);
    }
}
