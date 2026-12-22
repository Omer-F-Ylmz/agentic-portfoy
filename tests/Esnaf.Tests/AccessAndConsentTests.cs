using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Esnaf.Agent;
using Esnaf.Core;
using Esnaf.Knowledge;
using Esnaf.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;

namespace Esnaf.Tests;

public class AccessControlTests
{
    [Fact]
    public async Task Booking_with_a_strangers_phone_does_not_open_the_strangers_appointments()
    {
        await using var h = new AgentHarness();
        var victim = await h.F.Customer("0532 111 22 33");
        var hers = await h.F.Book(victim.Id, AgentHarness.Tue10);
        h.Llm.Call("prepare_booking", AgentHarness.BookArgs(h.F.Haircut, h.F.Ayse, AgentHarness.Tue10.AddHours(5))).Say("Onaylıyor musunuz?");
        await h.Agent.RespondAsync("Yarın 15:00 saç kesimi, Ali, 0532 111 22 33");
        h.Llm.CallWith("confirm", AgentHarness.ConfirmLast).Say("Oldu.");
        await h.Agent.RespondAsync("evet");
        await using var db = h.F.NewDb();
        var mine = await db.Appointments.SingleAsync(a => a.Id != hers.Id);

        var seen = Assert.IsAssignableFrom<IEnumerable<AppointmentInfo>>(await h.Tools.MyAppointments(mine.Code, "0532 111 22 33")).ToList();
        Assert.Equal([mine.Code], seen.Select(a => a.Code));
        Assert.DoesNotContain(hers.Code, JsonSerializer.Serialize(seen), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Family_members_on_one_phone_keep_their_own_names()
    {
        await using var h = new AgentHarness();
        var c = await h.F.Customer();
        await h.F.Booking.BookAsync(new BookingRequest(h.F.BusinessId, h.F.Haircut, h.F.Ayse, AgentHarness.Tue10, c.Id, "Elif"));
        await h.F.Book(c.Id, AgentHarness.Tue10.AddHours(5));
        await using var db = h.F.NewDb();
        Assert.Equal(["Elif", "Deniz"], (await db.Appointments.OrderBy(a => a.Id).ToListAsync()).Select(a => a.ContactName));
    }

    [Fact]
    public async Task One_phone_cannot_fill_the_calendar()
    {
        await using var f = new BookingFixture();
        var c = await f.Customer();
        for (var i = 0; i < BookingService.MaxActivePerCustomer; i++) await f.Book(c.Id, AgentHarness.Tue10.AddDays(i == 2 ? 6 : i));
        var ex = await Assert.ThrowsAsync<BookingException>(() => f.Book(c.Id, AgentHarness.Tue10.AddHours(5)));
        Assert.Equal(BookingError.TooManyBookings, ex.Error);
        await using (var db = f.NewDb())
        {
            var first = await db.Appointments.OrderBy(a => a.Id).FirstAsync();
            await f.Booking.CancelAsync(f.BusinessId, first.Code, c.Phone);
        }
        await f.Book(c.Id, AgentHarness.Tue10.AddHours(5));
    }

    [Fact]
    public async Task Guessing_codes_stays_locked_in_new_conversations_and_after_a_correct_answer()
    {
        await using var h = new AgentHarness();
        var victim = await h.F.Customer("0532 111 22 33");
        var hers = await h.F.Book(victim.Id, AgentHarness.Tue10);
        var attacker = await h.F.Customer("0555 999 88 77");
        var own = await h.F.Book(attacker.Id, AgentHarness.Tue10.AddHours(5));
        var guard = new VerificationGuard(h.F.Time);
        EsnafTools Fresh() => new(new EsnafSession(h.F.BusinessId, "203.0.113.7"), h.F.Booking, h.Kb, h.F.NewDb, h.F.Time, guard);

        for (var i = 0; i < VerificationGuard.MaxPerPhone; i++)
        {
            var tools = Fresh();
            Assert.Equal("needs_confirmation", (await tools.PrepareCancel(own.Code, "0555 999 88 77")).Status);
            var wrong = hers.Code == "000000" ? "000001" : "000000";
            Assert.Equal("not_found", (await tools.PrepareCancel(wrong, "0532 111 22 33")).Status);
        }
        Assert.Equal("locked", (await Fresh().PrepareCancel(hers.Code, "0532 111 22 33")).Status);
        Assert.Equal("needs_confirmation", (await Fresh().PrepareCancel(own.Code, "0555 999 88 77")).Status);

        for (var i = 0; i < VerificationGuard.MaxPerClient; i++) await Fresh().PrepareCancel("000000", $"0541 000 00 {i:D2}");
        Assert.Equal("locked", (await Fresh().PrepareCancel(own.Code, "0555 999 88 77")).Status);

        h.F.Time.Advance(VerificationGuard.Window);
        Assert.NotEqual("locked", (await Fresh().PrepareCancel(hers.Code, "0532 111 22 33")).Status);
    }
}

public class ConsentFlowTests
{
    [Theory]
    [InlineData("Kabul etmiyorum")]
    [InlineData("Olur mu?")]
    [InlineData("Tamam mı?")]
    [InlineData("tamam ama 15:00 olsun")]
    [InlineData("evet de fiyatı neydi")]
    [InlineData("evet iptal et")]
    [InlineData("ok, başka gün var mı")]
    [InlineData("evet?")]
    [InlineData("evet değiştirin")]
    [InlineData("doğru değil")]
    [InlineData("evet 11 olsun")]
    [InlineData("evet yarın olsun")]
    [InlineData("evet, iki kişi olarak kaydedin")]
    [InlineData("Tamam o zaman bırakın şimdi, oğluma sorayım")]
    [InlineData("Fiyat uymazsa vazgeçerim ama tamam, onaylayayım")]
    [InlineData("Sanırım doktorum bu hafta dinlenmemi söyledi, şimdi onaylamayayım")]
    [InlineData("Şimdilik kalsın")]
    [InlineData("peki")]
    [InlineData("Evet, para gelmeden hiçbir şeyi onaylamam")]
    public void Half_answers_are_not_consent_to_a_booking(string message) => Assert.False(Consent.IsExplicitYes(message));

    [Theory]
    [InlineData("Evet, onaylıyorum.")]
    [InlineData("tamam, teşekkürler!")]
    [InlineData("evet lütfen")]
    [InlineData("Evet, randevuyu oluşturun")]
    [InlineData("Evet, her şey doğru, onaylıyorum. Teşekkürler.")]
    [InlineData("evet tamam ✅")]
    [InlineData("tamamdır onay")]
    [InlineData("evet doğru yazın gitsin")]
    [InlineData("olsun yaz")]
    [InlineData("Olur, yaz")]
    [InlineData("tamam ya")]
    [InlineData("Onaylıyorum canım")]
    [InlineData("Peki, o zaman devam edin.")]
    [InlineData("Evet kesinleştirin lütfen")]
    [InlineData("Evet kızım, doğru yazmışsınız, teşekkür ederim")]
    [InlineData("Yes, that is correct, thank you")]
    [InlineData("Evet, böyle olsun")]
    [InlineData("EVET ONAYLIYORUM")]
    public void Polite_yes_is_consent(string message) => Assert.True(Consent.IsExplicitYes(message));

    [Fact]
    public void Cancel_words_only_confirm_a_cancellation() => Assert.True(Consent.IsExplicitYes("evet iptal edin", PendingKind.Cancel));

    [Fact]
    public void Change_words_only_confirm_a_change() => Assert.True(Consent.IsExplicitYes("Evet, değiştirin", PendingKind.Reschedule));

    private static async Task Prepare(AgentHarness h, DateTimeOffset start, string say, string user)
    {
        h.Llm.Call("prepare_booking", AgentHarness.BookArgs(h.F.Haircut, h.F.Ayse, start)).Say(say);
        await h.Agent.RespondAsync(user);
    }

    [Fact]
    public async Task A_new_draft_replaces_the_old_one()
    {
        await using var h = new AgentHarness();
        await Prepare(h, AgentHarness.Tue10, "Onaylıyor musunuz?", "Yarın 10:00 saç kesimi, Deniz 0532 111 22 33");
        var first = h.Session.Pending.Keys.Single();
        await Prepare(h, AgentHarness.Tue10.AddHours(5), "Onaylıyor musunuz?", "Yok, 15:00 olsun");
        h.Llm.Call("confirm", new() { ["confirmationId"] = first }).CallWith("confirm", _ => new() { ["confirmationId"] = h.Session.Pending.Keys.Single() }).Say("Tamam.");
        await h.Agent.RespondAsync("evet");
        await using var db = h.F.NewDb();
        Assert.Equal(AgentHarness.Tue10.AddHours(5), (await db.Appointments.SingleAsync()).StartUtc);
    }

    [Fact]
    public async Task No_drops_the_draft_so_a_later_yes_cannot_apply_it()
    {
        await using var h = new AgentHarness();
        await Prepare(h, AgentHarness.Tue10, "Onaylıyor musunuz?", "Yarın 10:00 saç kesimi, Deniz 0532 111 22 33");
        var id = h.Session.Pending.Keys.Single();
        h.Llm.Say("Peki. Fiyat listemizi ister misiniz?");
        await h.Agent.RespondAsync("Hayır, vazgeçtim");
        h.Llm.Call("confirm", new() { ["confirmationId"] = id }).Say("...");
        await h.Agent.RespondAsync("evet");
        Assert.Equal(0, await h.AppointmentCount());
    }

    [Fact]
    public async Task The_visitor_always_reads_what_will_be_applied()
    {
        await using var h = new AgentHarness();
        h.Llm.Call("prepare_booking", AgentHarness.BookArgs(h.F.Haircut, h.F.Ayse, AgentHarness.Tue10)).Say("Saç kesimi, Ayşe, 18 Mart 10:00. Onaylıyor musunuz?");
        var wrongDay = await h.Agent.RespondAsync("Yarın 10:00 saç kesimi, Deniz 0532 111 22 33");
        Assert.Contains("Onayınıza sunulan işlem: Saç kesimi · Ayşe · 17 Mart 2026", wrongDay.Text, StringComparison.Ordinal);

        h.Llm.Call("prepare_booking", AgentHarness.BookArgs(h.F.Haircut, h.F.Ayse, AgentHarness.Tue10)).Say("Saç kesimi, Ayşe, 17 Mart Salı 10:00. Onaylıyor musunuz?");
        var right = await h.Agent.RespondAsync("tekrar gösterir misin");
        Assert.DoesNotContain("Onayınıza sunulan işlem", right.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_yes_after_another_question_needs_the_summary_again()
    {
        await using var h = new AgentHarness();
        await Prepare(h, AgentHarness.Tue10, "Onaylıyor musunuz?", "Yarın 10:00 saç kesimi, Deniz 0532 111 22 33");
        var id = h.Session.Pending.Keys.Single();
        h.Llm.Say("Otoparkımız var. Başka bir sorunuz var mı?");
        await h.Agent.RespondAsync("Otopark var mı?");
        h.Llm.Call("confirm", new() { ["confirmationId"] = id }).Say("Bir kez daha onay alayım.");
        var again = await h.Agent.RespondAsync("evet");
        Assert.Equal(0, await h.AppointmentCount());
        Assert.Contains("Onayınıza sunulan işlem", again.Text, StringComparison.Ordinal);
        h.Llm.Call("confirm", new() { ["confirmationId"] = id }).Say("Randevunuz oluşturuldu.");
        await h.Agent.RespondAsync("evet");
        Assert.Equal(1, await h.AppointmentCount());
    }

    [Fact]
    public async Task Late_hours_are_found_even_when_the_first_days_are_full_of_early_ones()
    {
        await using var h = new AgentHarness();
        var days = Assert.IsAssignableFrom<IEnumerable<SlotDay>>(await h.Tools.FindSlots(h.F.Haircut, "2026-03-17", "2026-03-28", afterTime: "18:00")).ToList();
        Assert.Contains(days, d => d.Date == "2026-03-27");
        Assert.All(days.SelectMany(d => d.Times), t => Assert.True(string.CompareOrdinal(t, "18:00") >= 0));
    }

    [Fact]
    public async Task Trimmed_history_never_starts_with_an_orphan_tool_result()
    {
        await using var h = new AgentHarness();
        for (var i = 0; i < 25; i++)
        {
            h.Llm.Call("list_services", []).Say("Buyrun.");
            await h.Agent.RespondAsync("hizmetler?");
        }
        foreach (var sent in h.Llm.Seen)
        {
            Assert.Equal(ChatRole.User, sent[1].Role);
            Assert.True(sent.Count <= EsnafAgent.MaxHistoryMessages + 4);
        }
    }
}

public class ErasureCompletenessTests
{
    [Fact]
    public async Task Phone_written_into_a_handoff_text_is_erased_too()
    {
        await using var f = new BookingFixture();
        await using (var db = f.NewDb())
        {
            db.Handoffs.Add(new Handoff { BusinessId = f.BusinessId, Reason = "iade", Summary = "Ben Ayşe, 0532 123 45 67, iade istiyorum", CreatedAtUtc = f.Time.GetUtcNow() });
            db.Handoffs.Add(new Handoff { BusinessId = f.BusinessId, Reason = "soru", Summary = "0533 000 00 00 geri aransın", CreatedAtUtc = f.Time.GetUtcNow() });
            await db.SaveChangesAsync();
        }
        var r = await new PrivacyService(f.NewDb, f.Time).EraseCustomerAsync(f.BusinessId, "+90 532 123 45 67");
        Assert.Equal(new ErasureResult(true, 0, 1), r);
        await using var check = f.NewDb();
        var texts = await check.Handoffs.Select(h => h.Summary).ToListAsync();
        Assert.DoesNotContain(texts, t => t.Contains("Ayşe", StringComparison.Ordinal));
        Assert.Contains(texts, t => t.Contains("0533", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Expired_handoffs_lose_their_text_even_without_a_phone()
    {
        await using var f = new BookingFixture();
        await using (var db = f.NewDb())
        {
            db.Handoffs.Add(new Handoff { BusinessId = f.BusinessId, Reason = "Ayşe Hanım", Summary = "Ayşe, 0532 123 45 67", CreatedAtUtc = f.Time.GetUtcNow() });
            await db.SaveChangesAsync();
        }
        f.Time.Advance(TimeSpan.FromDays(800));
        await new PrivacyService(f.NewDb, f.Time).PurgeExpiredAsync();
        await using var check = f.NewDb();
        var h = await check.Handoffs.SingleAsync();
        Assert.DoesNotContain("Ayşe", h.Summary + h.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Erased_name_and_phone_are_gone_from_the_database_file()
    {
        var path = Path.Combine(Path.GetTempPath(), $"esnaf-silme-{Guid.NewGuid():N}.db");
        try
        {
            EsnafDb NewDb() => new(new DbContextOptionsBuilder<EsnafDb>().UseSqlite($"Data Source={path};Pooling=False").Options);
            var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(SlotEngineTests.Utc(2026, 3, 16, 8));
            await using (var db = NewDb())
            {
                await db.EnsureSchemaAsync();
                db.Businesses.Add(DemoSeed.Create());
                await db.SaveChangesAsync();
            }
            var booking = new BookingService(NewDb, time);
            var c = await booking.UpsertCustomerAsync(1, "Zümrüdüanka Özgünsoyad", "0532 987 65 43", true);
            await using (var db = NewDb())
            {
                var service = await db.Services.SingleAsync(s => s.Name == "Kadın saç kesimi");
                var staff = await db.Staff.SingleAsync(s => s.Name == "Ayşe");
                await booking.BookAsync(new BookingRequest(1, service.Id, staff.Id, AgentHarness.Tue10, c.Id, "Zümrüdüanka Özgünsoyad"));
            }
            Assert.Contains("Özgünsoyad", Encoding.UTF8.GetString(await File.ReadAllBytesAsync(path)), StringComparison.Ordinal);
            await new PrivacyService(NewDb, time).EraseCustomerAsync(1, "0532 987 65 43");
            var raw = Encoding.UTF8.GetString(await File.ReadAllBytesAsync(path));
            Assert.DoesNotContain("Özgünsoyad", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("5329876543", raw, StringComparison.Ordinal);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var p in new[] { path, path + "-wal", path + "-shm", path + "-journal" }) if (File.Exists(p)) File.Delete(p);
        }
    }

    [Fact]
    public async Task A_database_from_an_older_version_gets_the_new_column()
    {
        await using var f = new BookingFixture();
        var c = await f.Customer();
        await f.Book(c.Id, AgentHarness.Tue10);
        await using (var db = f.NewDb())
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE Appointments DROP COLUMN ContactName");
            await db.EnsureSchemaAsync();
            await db.EnsureSchemaAsync();
        }
        await using var check = f.NewDb();
        Assert.Null((await check.Appointments.SingleAsync()).ContactName);
        await f.Book(c.Id, AgentHarness.Tue10.AddHours(5));
    }
}

public class ExposureTests
{
    private sealed class Factory(Action<IWebHostBuilder> configure) : Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>
    {
        private readonly EsnafWebFactory _inner = new();
        public ScriptedChatClient Llm => _inner.Llm;

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            _inner.Configure(builder);
            configure(builder);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            _inner.Dispose();
        }
    }

    [Fact]
    public async Task Opening_endless_new_conversations_is_refused()
    {
        await using var f = new Factory(b => b.UseSetting("ESNAF_CONVERSATIONS_PER_HOUR", "3"));
        var c = f.CreateClient();
        string? first = null;
        for (var i = 0; i < 3; i++)
        {
            f.Llm.Say("Merhaba, buyrun.");
            var ok = await c.PostAsJsonAsync("/api/chat", new { message = "selam" });
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            first ??= (await ok.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("conversationId").GetString();
        }
        Assert.Equal(HttpStatusCode.TooManyRequests, (await c.PostAsJsonAsync("/api/chat", new { message = "selam" })).StatusCode);
        f.Llm.Say("Devam edelim.");
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync("/api/chat", new { conversationId = first, message = "devam" })).StatusCode);
    }

    [Fact]
    public async Task Daily_token_limit_covers_all_conversations()
    {
        await using var f = new Factory(b => b.UseSetting("ESNAF_DAILY_TOKENS", "1"));
        var c = f.CreateClient();
        f.Llm.Say("Merhaba, buyrun.");
        await c.PostAsJsonAsync("/api/chat", new { message = "selam" });
        var r = await (await c.PostAsJsonAsync("/api/chat", new { message = "selam" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(Program.DailyLimitMessage, r.GetProperty("reply").GetString());
    }

    [Theory]
    [InlineData("203.0.113.9", "203.0.113.9")]
    [InlineData("::ffff:203.0.113.9", "203.0.113.9")]
    [InlineData("2001:db8:1:2:aaaa:bbbb:cccc:dddd", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:2::/64")]
    public void Limits_count_the_network_of_an_ipv6_visitor(string address, string key) => Assert.Equal(key, ClientAddress.Key(IPAddress.Parse(address)));

    [Fact]
    public async Task Offline_reply_is_readable_turkish()
    {
        var r = await new OfflineChatClient().GetResponseAsync("selam");
        Assert.Equal("Asistan şu an çevrimdışı modda; randevu için salonu arayabilirsiniz.", r.Text);
    }

    [Fact]
    public void Pdf_that_unpacks_to_gigabytes_is_refused_before_parsing()
    {
        var path = Path.Combine(Path.GetTempPath(), $"esnaf-{Guid.NewGuid():N}.pdf");
        try
        {
            using (var fs = File.Create(path))
            {
                fs.Write("%PDF-1.7\n1 0 obj<</Length 1/Filter/FlateDecode>>stream\n"u8);
                using (var zip = new System.IO.Compression.ZLibStream(fs, System.IO.Compression.CompressionLevel.SmallestSize, leaveOpen: true))
                {
                    var zeros = new byte[1024 * 1024];
                    for (var i = 0; i < 300; i++) zip.Write(zeros);
                }
                fs.Write("\nendstream endobj"u8);
            }
            Assert.True(new FileInfo(path).Length < DocumentLoader.MaxFileBytes);
            var before = GC.GetTotalAllocatedBytes(precise: true);
            var ex = Assert.Throws<InvalidDataException>(() => DocumentLoader.Load(path));
            Assert.Contains("boyutu aşıyor", ex.Message, StringComparison.Ordinal);
            Assert.True(GC.GetTotalAllocatedBytes(precise: true) - before < 80L * 1024 * 1024);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
