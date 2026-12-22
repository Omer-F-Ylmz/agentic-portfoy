using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Esnaf.Core;
using Esnaf.Knowledge;
using Esnaf.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Esnaf.Tests;

public sealed class EsnafWebFactory : WebApplicationFactory<Program>
{
    public static readonly string Password = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(12));
    private static readonly string Hash = PasswordHash.Create(Password);
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"esnaf-web-{Guid.NewGuid():N}.db");
    public ScriptedChatClient Llm { get; } = new();
    public int ChatPerMinute { get; init; } = 100;
    public Func<IChatClient>? ChatOverride { get; init; }

    protected override void ConfigureWebHost(IWebHostBuilder builder) => Configure(builder);

    internal void Configure(IWebHostBuilder builder)
    {
        builder.UseSetting("ESNAF_DB", _db);
        builder.UseSetting("ESNAF_KNOWLEDGE_DB", $"file:kbweb-{Guid.NewGuid():N}?mode=memory&cache=shared");
        builder.UseSetting("ESNAF_SEED_DOCS", KnowledgeBaseTests.SamplesDir());
        builder.UseSetting("ESNAF_ADMIN_USER", "sahip");
        builder.UseSetting("ESNAF_ADMIN_HASH", Hash);
        builder.UseSetting("ESNAF_CHAT_PER_MINUTE", ChatPerMinute.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.ConfigureServices(s =>
        {
            s.RemoveAll<IEmbedder>();
            s.AddSingleton<IEmbedder, HashEmbedder>();
            s.RemoveAll<IChatClient>();
            s.AddSingleton(ChatOverride?.Invoke() ?? new ChatClientBuilder(Llm).UseFunctionInvocation().Build());
        });
    }

    public HttpClient Client() => CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    public Func<EsnafDb> Db => Services.GetRequiredService<Func<EsnafDb>>();

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        SqliteConnection.ClearAllPools();
        if (File.Exists(_db)) File.Delete(_db);
    }

    public static async Task<string> Token(HttpClient c, string path)
    {
        var html = await c.GetStringAsync(path);
        return Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
    }

    public static async Task<HttpClient> LoggedIn(EsnafWebFactory f)
    {
        var c = f.Client();
        var token = await Token(c, "/admin/login");
        var res = await c.PostAsync("/admin/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Username"] = "sahip", ["Password"] = Password, ["__RequestVerificationToken"] = token
        }));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.Equal("/admin", res.Headers.Location?.OriginalString);
        return c;
    }
}

public class WebTests
{
    [Fact]
    public async Task Home_page_has_widget_and_strict_headers()
    {
        await using var f = new EsnafWebFactory();
        var res = await f.Client().GetAsync("/");
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains("src=\"/widget.js\"", html);
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("script-src 'self'", res.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("nosniff", res.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", res.Headers.GetValues("X-Frame-Options").Single());
        Assert.False(res.Headers.Contains("Server"));
    }

    [Fact]
    public async Task Widget_renders_text_only()
    {
        await using var f = new EsnafWebFactory();
        var js = await f.Client().GetStringAsync("/widget.js");
        Assert.DoesNotContain("innerHTML", js);
        Assert.DoesNotContain("eval(", js);
        Assert.Contains("textContent", js);
    }

    [Fact]
    public async Task Chat_keeps_server_issued_conversation()
    {
        await using var f = new EsnafWebFactory();
        f.Llm.Say("Merhaba, nasıl yardımcı olabilirim?").Say("Pazar günleri kapalıyız. [kaynak: calisma-saatleri.md#calisma-saatleri]");
        var c = f.Client();
        var r1 = await (await c.PostAsJsonAsync("/api/chat", new { message = "selam" })).Content.ReadFromJsonAsync<JsonElement>();
        var id = r1.GetProperty("conversationId").GetString()!;
        Assert.Matches("^[0-9a-f]{32}$", id);
        var r2 = await (await c.PostAsJsonAsync("/api/chat", new { conversationId = id, message = "pazar açık mısınız" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(id, r2.GetProperty("conversationId").GetString());
        Assert.Equal("Pazar günleri kapalıyız.\n\nKaynak: Çalışma saatleri", r2.GetProperty("reply").GetString());
        Assert.Equal(4, f.Llm.Seen[^1].Count);
    }

    [Fact]
    public async Task Unknown_conversation_id_starts_fresh()
    {
        await using var f = new EsnafWebFactory();
        f.Llm.Say("ok");
        var r = await (await f.Client().PostAsJsonAsync("/api/chat", new { conversationId = new string('a', 32), message = "selam" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.NotEqual(new string('a', 32), r.GetProperty("conversationId").GetString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Empty_message_is_rejected(string message)
    {
        await using var f = new EsnafWebFactory();
        Assert.Equal(HttpStatusCode.BadRequest, (await f.Client().PostAsJsonAsync("/api/chat", new { message })).StatusCode);
    }

    [Fact]
    public async Task Long_message_is_rejected()
    {
        await using var f = new EsnafWebFactory();
        Assert.Equal(HttpStatusCode.BadRequest, (await f.Client().PostAsJsonAsync("/api/chat", new { message = new string('x', 1001) })).StatusCode);
    }

    [Fact]
    public async Task Chat_is_rate_limited_per_ip()
    {
        await using var f = new EsnafWebFactory { ChatPerMinute = 3 };
        for (var i = 0; i < 5; i++) f.Llm.Say("ok");
        var c = f.Client();
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++) codes.Add((await c.PostAsJsonAsync("/api/chat", new { message = "selam" })).StatusCode);
        Assert.Equal(3, codes.Count(x => x == HttpStatusCode.OK));
        Assert.Contains(HttpStatusCode.TooManyRequests, codes);
    }

    private sealed class FailingChat : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> m, ChatOptions? o = null, CancellationToken ct = default) => throw new HttpRequestException("provider down: secret-internal-detail");
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> m, ChatOptions? o = null, CancellationToken ct = default) => throw new NotSupportedException();
        public object? GetService(Type t, object? k = null) => null;
        public void Dispose() { }
    }

    [Fact]
    public async Task Provider_failure_returns_friendly_message_without_internals()
    {
        await using var f = new EsnafWebFactory { ChatOverride = () => new FailingChat() };
        var res = await f.Client().PostAsJsonAsync("/api/chat", new { message = "selam" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await res.Content.ReadAsStringAsync();
        Assert.Contains("yanıt veremiyorum", body);
        Assert.DoesNotContain("secret-internal-detail", body);
    }

    [Theory]
    [InlineData("/admin")]
    [InlineData("/admin/docs")]
    public async Task Admin_requires_login(string path)
    {
        await using var f = new EsnafWebFactory();
        var res = await f.Client().GetAsync(path);
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.StartsWith("http://localhost/admin/login", res.Headers.Location!.ToString());
    }

    [Theory]
    [InlineData("sahip", "yanlis-parola")]
    [InlineData("admin", "x")]
    [InlineData("", "")]
    public async Task Wrong_credentials_are_refused(string user, string pass)
    {
        await using var f = new EsnafWebFactory();
        var c = f.Client();
        var token = await EsnafWebFactory.Token(c, "/admin/login");
        var res = await c.PostAsync("/admin/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["Username"] = user, ["Password"] = pass, ["__RequestVerificationToken"] = token }));
        Assert.Contains("hata=1", res.Headers.Location!.ToString());
        Assert.Equal(HttpStatusCode.Redirect, (await c.GetAsync("/admin")).StatusCode);
    }

    [Fact]
    public async Task Login_without_antiforgery_is_rejected()
    {
        await using var f = new EsnafWebFactory();
        var res = await f.Client().PostAsync("/admin/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["Username"] = "sahip", ["Password"] = EsnafWebFactory.Password }));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Login_attempts_are_rate_limited()
    {
        await using var f = new EsnafWebFactory();
        var c = f.Client();
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 8; i++)
            codes.Add((await c.PostAsync("/admin/login", new FormUrlEncodedContent(new Dictionary<string, string> { ["Username"] = "sahip", ["Password"] = "x" }))).StatusCode);
        Assert.Contains(HttpStatusCode.TooManyRequests, codes);
        for (var i = 0; i < 8; i++) Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/admin/login")).StatusCode);
    }

    [Fact]
    public async Task Owner_sees_appointments_and_escaped_handoffs()
    {
        await using var f = new EsnafWebFactory();
        var c = await EsnafWebFactory.LoggedIn(f);
        await using (var db = f.Db())
        {
            db.Handoffs.Add(new Handoff { BusinessId = 1, Reason = "şikâyet", Summary = "<script>alert(1)</script>", CreatedAtUtc = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }
        var html = await c.GetStringAsync("/admin");
        Assert.Contains("Yaklaşan randevular", html);
        Assert.DoesNotContain("<script>alert(1)</script>", html);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html);
    }

    [Fact]
    public async Task Admin_post_without_token_is_rejected_and_with_token_works()
    {
        await using var f = new EsnafWebFactory();
        var c = await EsnafWebFactory.LoggedIn(f);
        int id;
        await using (var db = f.Db())
        {
            var h = new Handoff { BusinessId = 1, Reason = "x", Summary = "y", CreatedAtUtc = DateTimeOffset.UtcNow };
            db.Handoffs.Add(h);
            await db.SaveChangesAsync();
            id = h.Id;
        }
        var bad = await c.PostAsync($"/admin?handler=Resolve&id={id}", new FormUrlEncodedContent([]));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var token = await EsnafWebFactory.Token(c, "/admin");
        var ok = await c.PostAsync($"/admin?handler=Resolve&id={id}", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));
        Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);
        await using var db2 = f.Db();
        Assert.NotNull((await db2.Handoffs.FindAsync(id))!.ResolvedAtUtc);
    }

    private static MultipartFormDataContent Upload(string token, string fileName, byte[] bytes)
    {
        var form = new MultipartFormDataContent { { new StringContent(token), "__RequestVerificationToken" } };
        form.Add(new ByteArrayContent(bytes), "file", fileName);
        return form;
    }

    [Fact]
    public async Task Upload_ingests_and_sanitizes_name()
    {
        await using var f = new EsnafWebFactory();
        var c = await EsnafWebFactory.LoggedIn(f);
        var token = await EsnafWebFactory.Token(c, "/admin/docs");
        var res = await c.PostAsync("/admin/docs?handler=Upload", Upload(token, "..\\\\..\\\\kış kampanyası.md", "## Kampanya\nOcak boyunca fön 200 TL."u8.ToArray()));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains("kis-kampanyasi.md", html, StringComparison.Ordinal);
        var kb = f.Services.GetRequiredService<KnowledgeService>();
        Assert.Contains(kb.Base.Chunks, ch => ch.Text.Contains("fön 200 TL", StringComparison.Ordinal));
        Assert.DoesNotContain(kb.Base.Chunks, ch => ch.SourceId.Contains("..", StringComparison.Ordinal) || ch.SourceId.Contains('/'));
    }

    [Theory]
    [InlineData("virus.exe", "MZ")]
    [InlineData("sahte.pdf", "bu bir pdf degil")]
    public async Task Bad_uploads_are_refused(string name, string content)
    {
        await using var f = new EsnafWebFactory();
        var c = await EsnafWebFactory.LoggedIn(f);
        var token = await EsnafWebFactory.Token(c, "/admin/docs");
        var before = f.Services.GetRequiredService<KnowledgeService>().Base.Count;
        var res = await c.PostAsync("/admin/docs?handler=Upload", Upload(token, name, System.Text.Encoding.UTF8.GetBytes(content)));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal(before, f.Services.GetRequiredService<KnowledgeService>().Base.Count);
    }

    [Fact]
    public async Task Delete_removes_document_and_logout_ends_session()
    {
        await using var f = new EsnafWebFactory();
        var c = await EsnafWebFactory.LoggedIn(f);
        var token = await EsnafWebFactory.Token(c, "/admin/docs");
        var res = await c.PostAsync("/admin/docs?handler=Delete", new FormUrlEncodedContent(new Dictionary<string, string> { ["source"] = "sss.md", ["__RequestVerificationToken"] = token }));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.DoesNotContain(f.Services.GetRequiredService<KnowledgeService>().Sources(), s => s.Source == "sss.md");
        token = await EsnafWebFactory.Token(c, "/admin");
        await c.PostAsync("/admin/logout", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));
        Assert.Equal(HttpStatusCode.Redirect, (await c.GetAsync("/admin")).StatusCode);
    }

    [Fact]
    public async Task Seed_creates_demo_business_and_documents()
    {
        await using var f = new EsnafWebFactory();
        _ = f.Client();
        await using var db = f.Db();
        Assert.Equal(1, await db.Businesses.CountAsync());
        Assert.True(f.Services.GetRequiredService<KnowledgeService>().Base.Count >= 25);
    }

    [Fact]
    public void Password_hash_round_trips_and_rejects()
    {
        var h = PasswordHash.Create("çok-gizli");
        Assert.StartsWith("pbkdf2$210000$", h);
        Assert.True(PasswordHash.Verify("çok-gizli", h));
        Assert.False(PasswordHash.Verify("cok-gizli", h));
        Assert.False(PasswordHash.Verify("x", null));
        Assert.False(PasswordHash.Verify("x", "pbkdf2$1$a$b"));
        Assert.False(PasswordHash.Verify("x", "garbage"));
        Assert.NotEqual(h, PasswordHash.Create("çok-gizli"));
    }
}
