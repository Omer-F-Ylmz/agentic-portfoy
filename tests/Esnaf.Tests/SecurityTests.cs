using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Esnaf.Core;
using Esnaf.Knowledge;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Esnaf.Tests;

public class SecurityTests
{
    private sealed class CostlyChat : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> m, ChatOptions? o = null, CancellationToken ct = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "Merhaba, buyrun.")) { Usage = new UsageDetails { TotalTokenCount = 25_000 } });
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> m, ChatOptions? o = null, CancellationToken ct = default) => throw new NotSupportedException();
        public object? GetService(Type t, object? k = null) => null;
        public void Dispose() { }
    }

    [Fact]
    public async Task Token_budget_is_per_conversation_not_global()
    {
        await using var f = new EsnafWebFactory { ChatOverride = () => new CostlyChat() };
        var c = f.Client();
        string? id = null;
        var replies = new List<string>();
        for (var i = 0; i < 4; i++)
        {
            var r = await (await c.PostAsJsonAsync("/api/chat", new { conversationId = id, message = "selam" })).Content.ReadFromJsonAsync<JsonElement>();
            id = r.GetProperty("conversationId").GetString();
            replies.Add(r.GetProperty("reply").GetString()!);
        }
        Assert.Equal(Program.LimitMessage, replies[^1]);
        var fresh = await (await c.PostAsJsonAsync("/api/chat", new { message = "selam" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Merhaba, buyrun.", fresh.GetProperty("reply").GetString());
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"message\":123}")]
    [InlineData("{\"message\":\"a\",\"conversationId\":{\"$ne\":null}}")]
    [InlineData("{\"message\":\"\\u0000\\u202e<script>\"}")]
    [InlineData("{\"message\":\"a\",\"conversationId\":\"../../etc/passwd\"}")]
    public async Task Malformed_chat_requests_never_500(string body)
    {
        await using var f = new EsnafWebFactory();
        for (var i = 0; i < 3; i++) f.Llm.Say("tamam");
        var res = await f.Client().PostAsync("/api/chat", new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.NotEqual(HttpStatusCode.InternalServerError, res.StatusCode);
        Assert.DoesNotContain("   at ", await res.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(".pdf")]
    [InlineData(".md")]
    [InlineData(".txt")]
    public async Task Random_upload_bytes_never_500(string ext)
    {
        await using var f = new EsnafWebFactory();
        var c = await EsnafWebFactory.LoggedIn(f);
        var rng = new Random(42);
        for (var i = 0; i < 5; i++)
        {
            var bytes = new byte[rng.Next(1, 20_000)];
            rng.NextBytes(bytes);
            if (ext == ".pdf" && i % 2 == 0) "%PDF-1.7\n"u8.CopyTo(bytes);
            var token = await EsnafWebFactory.Token(c, "/admin/docs");
            var form = new MultipartFormDataContent { { new StringContent(token), "__RequestVerificationToken" } };
            form.Add(new ByteArrayContent(bytes), "file", "rastgele" + ext);
            var res = await c.PostAsync("/admin/docs?handler=Upload", form);
            Assert.True(res.StatusCode is HttpStatusCode.OK or HttpStatusCode.BadRequest, $"{ext} #{i}: {res.StatusCode}");
        }
    }

    [Fact]
    public void Pdf_page_limit_is_enforced()
    {
        var path = Path.Combine(Path.GetTempPath(), $"esnaf-{Guid.NewGuid():N}.pdf");
        try
        {
            var b = new PdfDocumentBuilder();
            var font = b.AddStandard14Font(Standard14Font.Helvetica);
            for (var i = 0; i <= DocumentLoader.MaxPdfPages; i++)
                b.AddPage(UglyToad.PdfPig.Content.PageSize.A4).AddText("x", 10, new UglyToad.PdfPig.Core.PdfPoint(50, 700), font);
            File.WriteAllBytes(path, b.Build());
            Assert.Throws<InvalidDataException>(() => DocumentLoader.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Text_limit_is_enforced()
    {
        var path = Path.Combine(Path.GetTempPath(), $"esnaf-{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllText(path, new string('a', DocumentLoader.MaxTextChars + 1));
            Assert.Throws<InvalidDataException>(() => DocumentLoader.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Kvkk_page_requires_login_and_erases()
    {
        await using var f = new EsnafWebFactory();
        Assert.Equal(HttpStatusCode.Redirect, (await f.Client().GetAsync("/admin/kvkk")).StatusCode);
        var c = await EsnafWebFactory.LoggedIn(f);
        var booking = new BookingService(f.Db, TimeProvider.System);
        var cust = await booking.UpsertCustomerAsync(1, "Ayla", "0532 777 66 55", true);
        var token = await EsnafWebFactory.Token(c, "/admin/kvkk");
        var res = await c.PostAsync("/admin/kvkk?handler=Erase", new FormUrlEncodedContent(new Dictionary<string, string> { ["Phone"] = "0532 777 66 55", ["__RequestVerificationToken"] = token }));
        Assert.Contains("silindi", await res.Content.ReadAsStringAsync());
        await using var db = f.Db();
        var after = await db.Customers.SingleAsync(x => x.Id == cust.Id);
        Assert.Equal(PrivacyService.ErasedName, after.Name);
        Assert.DoesNotContain("777", after.Phone);
    }
}

public class PrivacyTests
{
    [Fact]
    public async Task Erase_anonymizes_cancels_future_and_clears_handoffs()
    {
        await using var f = new BookingFixture();
        var c = await f.Customer();
        await f.Book(c.Id, SlotEngineTests.Utc(2026, 3, 17, 10));
        await using (var db = f.NewDb())
        {
            db.Handoffs.Add(new Handoff { BusinessId = f.BusinessId, Reason = "x", Summary = "Deniz şikâyet etti", Phone = c.Phone, CustomerName = "Deniz", CreatedAtUtc = f.Time.GetUtcNow() });
            await db.SaveChangesAsync();
        }
        var privacy = new PrivacyService(f.NewDb, f.Time);
        var r = await privacy.EraseCustomerAsync(f.BusinessId, "0532 111 22 33");
        Assert.Equal(new ErasureResult(true, 1, 1), r);
        await using var check = f.NewDb();
        Assert.Equal(PrivacyService.ErasedName, (await check.Customers.SingleAsync()).Name);
        Assert.Null((await check.Customers.SingleAsync()).KvkkConsentAtUtc);
        Assert.Equal(AppointmentStatus.Cancelled, (await check.Appointments.SingleAsync()).Status);
        var h = await check.Handoffs.SingleAsync();
        Assert.Null(h.Phone);
        Assert.DoesNotContain("Deniz", h.Summary);
        Assert.False((await privacy.EraseCustomerAsync(f.BusinessId, "0532 111 22 33")).Found);
    }

    [Fact]
    public async Task Purge_anonymizes_only_expired_customers()
    {
        await using var f = new BookingFixture();
        var old = await f.Customer("0533 000 11 22");
        await f.Book(old.Id, SlotEngineTests.Utc(2026, 3, 17, 10));
        f.Time.Advance(TimeSpan.FromDays(600));
        var recent = await f.Customer("0534 000 11 22");
        f.Time.Advance(TimeSpan.FromDays(200));
        var n = await new PrivacyService(f.NewDb, f.Time).PurgeExpiredAsync();
        Assert.Equal(1, n);
        await using var db = f.NewDb();
        Assert.Equal(PrivacyService.ErasedName, (await db.Customers.SingleAsync(x => x.Id == old.Id)).Name);
        Assert.Equal("Deniz", (await db.Customers.SingleAsync(x => x.Id == recent.Id)).Name);
    }

    [Fact]
    public async Task Invalid_phone_finds_nothing()
    {
        await using var f = new BookingFixture();
        Assert.False((await new PrivacyService(f.NewDb, f.Time).EraseCustomerAsync(f.BusinessId, "' OR 1=1")).Found);
    }
}
