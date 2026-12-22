using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Nobetci.Agent;
using Nobetci.Core;
using Nobetci.Web;
using Nobetci.Web.Pages.Panel;
using Omer.AgentKit;

namespace Nobetci.Tests;

/// <summary>The real application with the demo site, a database file of its own and a clock that stands still.</summary>
public sealed class WebHost : IAsyncDisposable
{
    public const string Code = "TEST-CODE";
    public const string ManagerPassword = "yonetici-parola";
    public const string AuditorPassword = "denetci-parola";
    private static readonly string ManagerHash = SecretHash.Create(ManagerPassword);
    private static readonly string AuditorHash = SecretHash.Create(AuditorPassword);

    private readonly string _dir;
    private readonly bool _keepDir;
    private readonly WebApplicationFactory<Program> _app;

    public WebHost(string? directory = null, string? managerHash = null, bool demo = true, params (string Key, string Value)[] settings)
    {
        _keepDir = directory is not null;
        _dir = directory ?? Directory.CreateTempSubdirectory("nobetci-").FullName;
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("NOBETCI_DB", Path.Combine(_dir, "nobetci.db"));
            b.UseSetting("NOBETCI_KEY", Convert.ToBase64String(new byte[32]));
            b.UseSetting("NOBETCI_KEYS_DIR", Path.Combine(_dir, "keys"));
            b.UseSetting("NOBETCI_USERS", $"yonetici:manager:{managerHash ?? ManagerHash};denetci:auditor:{AuditorHash}");
            b.UseSetting("NOBETCI_LLM", "offline");
            b.UseSetting("NOBETCI_JOBS", "off");
            b.UseSetting("NOBETCI_DEMO", demo ? "1" : "0");
            b.UseSetting("NOBETCI_DEMO_CODE", Code);
            foreach (var (key, value) in settings) b.UseSetting(key, value);
            b.ConfigureTestServices(s =>
            {
                s.Replace(ServiceDescriptor.Singleton<TimeProvider>(Time));
                s.AddSingleton<IStartupFilter, TestAddress>();
            });
        });
        try
        {
            _ = _app.Services;
        }
        catch
        {
            _app.Dispose();
            CleanUp();
            throw;
        }
    }

    private void CleanUp()
    {
        if (_keepDir) return;
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, true);
    }

    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 21, 8, 0, 0, TimeSpan.Zero));

    public T Get<T>() where T : notnull => _app.Services.GetRequiredService<T>();

    public int SiteId => Get<SiteContext>().Id;

    public NobetciDb Db() => Get<NobetciStore>().Read();

    public HttpClient Client(string? ip = null)
    {
        var c = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        if (ip is not null) c.DefaultRequestHeaders.Add("X-Test-Ip", ip);
        return c;
    }

    public async Task<HttpClient> SignedIn(string user = "yonetici")
    {
        var c = Client();
        var r = await c.Submit("/panel/giris", "/panel/giris", ("Name", user), ("Password", user == "yonetici" ? ManagerPassword : AuditorPassword));
        Assert.Equal("/panel", r.Headers.Location?.OriginalString);
        return c;
    }

    public int Unit(string code)
    {
        using var db = Db();
        return db.Units.AsEnumerable().Single(u => u.Code == code).Id;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        CleanUp();
    }

    private sealed class TestAddress : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((ctx, go) =>
            {
                ctx.Connection.RemoteIpAddress = IPAddress.Parse(ctx.Request.Headers["X-Test-Ip"].FirstOrDefault() ?? "203.0.113.9");
                return go();
            });
            next(app);
        };
    }
}

public static partial class Browser
{
    public static async Task<string> Html(this HttpClient c, string path)
    {
        var r = await c.GetAsync(path);
        Assert.True(r.StatusCode == HttpStatusCode.OK, $"{path}: {(int)r.StatusCode}");
        return WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync());
    }

    /// <summary>Opens a page, takes its form token and posts, like a browser does.</summary>
    public static async Task<HttpResponseMessage> Submit(this HttpClient c, string page, string target, params (string Key, string Value)[] fields)
    {
        var fieldsWithToken = fields.Select(f => KeyValuePair.Create(f.Key, f.Value)).Append(KeyValuePair.Create("__RequestVerificationToken", await c.Token(page)));
        return await c.PostAsync(target, new FormUrlEncodedContent(fieldsWithToken));
    }

    /// <summary>Posts, follows the redirect and returns the page with the result message on it.</summary>
    public static async Task<string> Do(this HttpClient c, string page, string target, params (string Key, string Value)[] fields)
    {
        var r = await c.Submit(page, target, fields);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        return await c.Html(r.Headers.Location!.OriginalString);
    }

    public static async Task<string> Token(this HttpClient c, string page) =>
        TokenRx().Match(await (await c.GetAsync(page)).Content.ReadAsStringAsync()) is { Success: true } m ? m.Groups[1].Value : throw new InvalidOperationException("No form on " + page);

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenRx();
}

public partial class PublicPageTests
{
    private static Task<HttpResponseMessage> Send(HttpClient c, string text, string code = "test code", string block = "B", string no = "4") =>
        c.Submit("/", "/", ("Block", block), ("No", no), ("Code", code), ("Message", text));

    private static async Task<string> Body(HttpResponseMessage r) => WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync());

    [Fact]
    public async Task A_resident_reports_and_follows_a_fault()
    {
        await using var h = new WebHost();
        var c = h.Client();
        var html = await Body(await Send(c, "Merdiven boşluğunda lamba yanmıyor"));
        var tracking = CodeRx().Match(html).Groups[1].Value;
        Assert.Equal(10, tracking.Length);
        var seen = await Body(await c.Submit("/takip", "/takip", ("TrackingCode", tracking.ToLowerInvariant())));
        Assert.Contains("İnceleniyor", seen, StringComparison.Ordinal);
        await h.Get<Watch>().StepAsync();
        seen = await Body(await c.Submit("/takip", "/takip", ("TrackingCode", tracking)));
        Assert.Contains("Açık, konu: Elektrik", seen, StringComparison.Ordinal);
        Assert.DoesNotContain("B-4", seen, StringComparison.Ordinal);
        Assert.DoesNotContain("Merdiven", seen, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("WRONG-CODE", "B", "4")]
    [InlineData("TEST-CODE", "Z", "4")]
    [InlineData("TEST-CODE", "B", "999")]
    [InlineData("", "B", "4")]
    public async Task Without_the_right_code_nothing_is_saved_and_the_answer_does_not_tell_why(string code, string block, string no)
    {
        await using var h = new WebHost();
        await using var db = h.Db();
        var before = await db.Messages.CountAsync();
        var html = await Body(await Send(h.Client(), "Kapı bozuk, kapanmıyor", code, block, no));
        Assert.Contains("Daire ya da erişim kodu yanlış", html, StringComparison.Ordinal);
        Assert.Equal(before, await db.Messages.CountAsync());
    }

    [Fact]
    public async Task Someone_who_smells_gas_reads_what_to_do_even_with_a_wrong_code()
    {
        await using var h = new WebHost();
        var html = await Body(await Send(h.Client(), "Bodrumda çok gaz kokuyor", "yanlis"));
        Assert.Contains("187", html[..html.IndexOf("<footer", StringComparison.Ordinal)], StringComparison.Ordinal);
        Assert.Contains("ULAŞMADI", html, StringComparison.Ordinal);
        Assert.DoesNotContain("haber verildi", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_emergency_opens_an_order_before_the_page_answers()
    {
        await using var h = new WebHost();
        var html = await Body(await Send(h.Client(), "Asansörde mahsur kaldık yardım edin"));
        Assert.Contains("Acil bildiriminiz alındı", html, StringComparison.Ordinal);
        await using var db = h.Db();
        Assert.Contains(await db.Orders.ToListAsync(), o => o.Priority == Priority.Emergency && o.Category == Category.Elevator);
    }

    [Fact]
    public async Task Wrong_codes_lock_one_visitor_out_and_not_the_flat()
    {
        await using var h = new WebHost();
        var guard = h.Get<AttemptGuard>();
        for (var i = 0; i < AttemptGuard.Max; i++) guard.Failed("daire:B:4|198.51.100.7");
        Assert.Contains("çok fazla hatalı kod", await Body(await Send(h.Client("198.51.100.7"), "Kapı bozuk, kapanmıyor")), StringComparison.Ordinal);
        Assert.Contains("Bildiriminiz alındı", await Body(await Send(h.Client("198.51.100.8"), "Kapı bozuk, kapanmıyor")), StringComparison.Ordinal);
        h.Time.Advance(AttemptGuard.Window);
        Assert.Contains("Bildiriminiz alındı", await Body(await Send(h.Client("198.51.100.7"), "Kapı bozuk, kapanmıyor")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_form_is_limited_per_visitor()
    {
        await using var h = new WebHost();
        var c = h.Client();
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 12; i++) codes.Add((await Send(c, "ab")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, codes[^1]);
        Assert.Equal(HttpStatusCode.OK, codes[0]);
        Assert.Equal(HttpStatusCode.OK, (await h.Client("198.51.100.8").GetAsync("/")).StatusCode);
    }

    [Fact]
    public async Task A_forged_forwarded_address_changes_nothing_without_a_trusted_proxy()
    {
        await using var h = new WebHost();
        h.Get<AttemptGuard>();
        var c = h.Client();
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 12; i++)
        {
            c.DefaultRequestHeaders.Remove("X-Forwarded-For");
            c.DefaultRequestHeaders.Add("X-Forwarded-For", $"198.51.100.{i}");
            codes.Add((await Send(c, "ab")).StatusCode);
        }
        Assert.Contains(HttpStatusCode.TooManyRequests, codes);
    }

    [Fact]
    public async Task Every_page_carries_the_security_headers_and_no_inline_code()
    {
        await using var h = new WebHost();
        var c = await h.SignedIn();
        int order;
        await using (var db = h.Db()) order = await db.Messages.Select(m => m.WorkOrderId).FirstOrDefaultAsync() ?? 0;
        if (order == 0)
        {
            await h.Get<Watch>().StepAsync();
            await using var db = h.Db();
            order = await db.Orders.Select(o => o.Id).FirstAsync();
        }
        string[] pages = ["/", "/takip", "/aydinlatma", "/panel", "/panel/isler", $"/panel/isler/{order}", "/panel/onaylar", "/panel/aidat", $"/panel/aidat/{h.Unit("B-3")}", "/panel/banka", "/panel/rapor", "/panel/kayitlar", "/panel/site"];
        foreach (var p in pages)
        {
            var r = await c.GetAsync(p);
            Assert.True(r.StatusCode == HttpStatusCode.OK, $"{p}: {r.StatusCode}");
            Assert.StartsWith("default-src 'none'", r.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
            Assert.Equal("nosniff", r.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.False(r.Headers.Contains("Server"));
            if (p.StartsWith("/panel", StringComparison.Ordinal)) Assert.True(r.Headers.CacheControl?.NoStore);
            Assert.DoesNotMatch(InlineRx(), await r.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task Unknown_pages_and_foreign_hosts_are_turned_away()
    {
        await using var h = new WebHost();
        var c = h.Client();
        var missing = await c.GetAsync("/yok");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Contains("Böyle bir sayfa yok", await Body(missing), StringComparison.Ordinal);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/") { Headers = { Host = "baska.example" } };
        Assert.Equal(HttpStatusCode.BadRequest, (await c.SendAsync(request)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/health")).StatusCode);
    }

    [GeneratedRegex("class=\"code\">([A-Z0-9]{10})<")]
    private static partial Regex CodeRx();

    [GeneratedRegex(@"<script|\sstyle=|\son[a-z]+=|javascript:", RegexOptions.IgnoreCase)]
    private static partial Regex InlineRx();
}

public class PanelAccessTests
{
    [Fact]
    public async Task Every_panel_address_asks_for_a_login()
    {
        await using var h = new WebHost();
        var c = h.Client();
        var routes = h.Get<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Select(e => "/" + e.RoutePattern.RawText?.TrimStart('/')).Where(r => r.StartsWith("/panel", StringComparison.Ordinal)).Distinct().ToList();
        Assert.True(routes.Count >= 11, string.Join(' ', routes));
        foreach (var route in routes.Where(r => r != "/panel/giris"))
        {
            var r = await c.GetAsync(route.Replace("{id:int}", "1", StringComparison.Ordinal));
            Assert.True(r.StatusCode == HttpStatusCode.Redirect && r.Headers.Location!.OriginalString.Contains("/panel/giris", StringComparison.Ordinal), route);
        }
    }

    [Fact]
    public async Task Login_sets_a_strict_cookie_and_stays_on_this_site()
    {
        await using var h = new WebHost();
        var c = h.Client();
        var r = await c.Submit("/panel/giris", "/panel/giris?returnUrl=https%3A%2F%2Fevil.example%2F", ("Name", "yonetici"), ("Password", WebHost.ManagerPassword));
        Assert.Equal("/panel", r.Headers.Location!.OriginalString);
        var cookie = r.Headers.GetValues("Set-Cookie").Single(v => v.StartsWith("nobetci_panel=", StringComparison.Ordinal));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Çınar Sitesi", await c.Html("/panel"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("yonetici", "yanlis")]
    [InlineData("yok", "yanlis")]
    [InlineData("Yonetici", WebHost.ManagerPassword)]
    [InlineData("denetci", WebHost.ManagerPassword)]
    public async Task Wrong_logins_get_one_answer_and_leave_a_trace(string name, string password)
    {
        await using var h = new WebHost();
        var r = await h.Client().Submit("/panel/giris", "/panel/giris", ("Name", name), ("Password", password));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("Kullanıcı adı ya da parola yanlış", WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync()), StringComparison.Ordinal);
        await using var db = h.Db();
        var trace = await db.Audit.OrderByDescending(a => a.Seq).FirstAsync();
        Assert.Equal("login.failed", trace.Action);
        Assert.Equal(name is "yonetici" or "denetci" ? name : "bilinmeyen", trace.Actor);
    }

    [Fact]
    public async Task Guessing_a_password_locks_that_address_only()
    {
        await using var h = new WebHost();
        var guard = h.Get<AttemptGuard>();
        for (var i = 0; i < AttemptGuard.Max; i++) guard.Failed("giris:yonetici|198.51.100.7");
        var locked = await h.Client("198.51.100.7").Submit("/panel/giris", "/panel/giris", ("Name", "yonetici"), ("Password", WebHost.ManagerPassword));
        Assert.Equal(HttpStatusCode.OK, locked.StatusCode);
        var open = await h.Client("198.51.100.8").Submit("/panel/giris", "/panel/giris", ("Name", "yonetici"), ("Password", WebHost.ManagerPassword));
        Assert.Equal(HttpStatusCode.Redirect, open.StatusCode);
    }

    [Fact]
    public async Task A_new_password_ends_the_old_session()
    {
        var dir = Directory.CreateTempSubdirectory("nobetci-").FullName;
        try
        {
            string cookie;
            await using (var h = new WebHost(dir))
            {
                var r = await h.Client().Submit("/panel/giris", "/panel/giris", ("Name", "yonetici"), ("Password", WebHost.ManagerPassword));
                cookie = r.Headers.GetValues("Set-Cookie").Single(v => v.StartsWith("nobetci_panel=", StringComparison.Ordinal)).Split(';')[0];
            }
            foreach (var (hash, expected) in new[] { ((string?)null, HttpStatusCode.OK), (SecretHash.Create("baska-parola"), HttpStatusCode.Redirect) })
            {
                await using var h = new WebHost(dir, hash);
                var c = h.Client();
                c.DefaultRequestHeaders.Add("Cookie", cookie);
                Assert.Equal(expected, (await c.GetAsync("/panel")).StatusCode);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task A_form_without_its_token_is_refused()
    {
        await using var h = new WebHost();
        var c = await h.SignedIn();
        var r = await c.PostAsync("/panel/site?handler=Vendor", new FormUrlEncodedContent([KeyValuePair.Create("name", "Kaçak Usta"), KeyValuePair.Create("category", "Water")]));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        await using var db = h.Db();
        Assert.False(await db.Vendors.AnyAsync(v => v.Name == "Kaçak Usta"));
    }

    [Fact]
    public async Task An_auditor_can_read_and_approve_but_change_nothing()
    {
        await using var h = new WebHost();
        await h.Get<Watch>().StepAsync();
        var c = await h.SignedIn("denetci");
        await using var db = h.Db();
        var rows = await db.Audit.CountAsync();
        var order = await db.Orders.Select(o => o.Id).FirstAsync();
        var pages = new Dictionary<Type, string>
        {
            [typeof(OrderModel)] = $"/panel/isler/{order}", [typeof(ApprovalsModel)] = "/panel/onaylar", [typeof(DuesModel)] = "/panel/aidat", [typeof(UnitModel)] = $"/panel/aidat/{h.Unit("A-1")}",
            [typeof(BankModel)] = "/panel/banka", [typeof(ReportModel)] = "/panel/rapor", [typeof(SiteModel)] = "/panel/site",
        };
        var token = await c.Token("/panel/onaylar");
        var tried = 0;
        foreach (var type in typeof(PanelPage).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(PanelPage))))
            foreach (var m in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Where(m => m.Name.StartsWith("OnPost", StringComparison.Ordinal)))
            {
                var handler = m.Name["OnPost".Length..].Replace("Async", "", StringComparison.Ordinal);
                if (type == typeof(ApprovalsModel) && handler is "Approve" or "Reject") continue;
                var r = await c.PostAsync(pages[type] + (handler.Length > 0 ? "?handler=" + handler : ""), new FormUrlEncodedContent([KeyValuePair.Create("__RequestVerificationToken", token)]));
                Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
                Assert.Contains("yalnız yönetici", await c.Html(r.Headers.Location!.OriginalString), StringComparison.Ordinal);
                tried++;
            }
        Assert.True(tried >= 22, tried.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(rows, await db.Audit.CountAsync());
        Assert.DoesNotContain("Bütün dairelere borç yaz", await c.Html("/panel/aidat"), StringComparison.Ordinal);
    }
}

public class PanelWorkTests
{
    private static async Task<int> OrderWith(WebHost h, string text)
    {
        var m = await h.Get<OrderService>().ReceiveAsync(h.SiteId, h.Unit("A-5"), text);
        return await h.Get<OrderService>().ApplyAsync(m.MessageId, new TriageDecision(Category.Water, Priority.Normal, text, "Bodrum", "rule"));
    }

    [Fact]
    public async Task What_residents_write_is_shown_as_text()
    {
        await using var h = new WebHost();
        var order = await OrderWith(h, "<script>alert(1)</script> \" onmouseover=\"x");
        var c = await h.SignedIn();
        var raw = await (await c.GetAsync($"/panel/isler/{order}")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("<script>", raw, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;", raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_front_page_shows_the_state_of_every_flat()
    {
        await using var h = new WebHost();
        await h.Get<OrderService>().ReceiveAsync(h.SiteId, h.Unit("A-9"), "mutfakta yangın çıktı");
        await h.Get<Watch>().StepAsync();
        var html = await (await h.SignedIn()).Html("/panel");
        Assert.Contains("Daire A-9: acil iş var", html, StringComparison.Ordinal);
        Assert.Matches("class=\"win lamp[^\"]*\" href=\"/panel/aidat/" + h.Unit("B-4") + "\"", html);
        Assert.Matches("class=\"win shutter\" href=\"/panel/aidat/" + h.Unit("B-3") + "\"", html);
        Assert.Contains("ACİL: yangın", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_manager_carries_an_order_from_quote_to_payment()
    {
        await using var h = new WebHost();
        var order = await OrderWith(h, "Hidrofor ses yapıyor");
        var c = await h.SignedIn();
        var page = $"/panel/isler/{order}";
        await using var db = h.Db();
        var vendor = await db.Vendors.Where(v => v.Name == "Pınar Tesisat").Select(v => v.Id).SingleAsync();
        var v = ("vendorId", vendor.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Contains("Usta atandı", await c.Do(page, page + "?handler=Assign", v), StringComparison.Ordinal);
        Assert.Contains("Teklif kaydedildi", await c.Do(page, page + "?handler=Quote", v, ("amount", "4.500,50"), ("note", "parça dahil")), StringComparison.Ordinal);
        Assert.Contains("Tutar okunamadı", await c.Do(page, page + "?handler=Quote", v, ("amount", "dört bin")), StringComparison.Ordinal);
        var quote = await db.Quotes.SingleAsync();
        Assert.Equal(450_050, quote.Amount.Kurus);
        Assert.Contains("harcama kaydedildi", await c.Do(page, page + "?handler=Spend", ("quoteId", quote.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))), StringComparison.Ordinal);
        Assert.Contains("Durum değişti: Çalışılıyor", await c.Do(page, page + "?handler=Move", ("to", "InProgress")), StringComparison.Ordinal);
        Assert.Contains("Bu durum değişikliği yapılamaz", await c.Do(page, page + "?handler=Move", ("to", "Verified")), StringComparison.Ordinal);
        Assert.Contains("okunamayan bir değer", await c.Do(page, page + "?handler=Move", ("to", "Bitti")), StringComparison.Ordinal);
        Assert.Contains("Konu ve öncelik kaydedildi", await c.Do(page, page + "?handler=Correct", ("category", "Heating"), ("priority", "High")), StringComparison.Ordinal);
        Assert.Equal(1, await db.Expenses.CountAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/panel/isler/99999")).StatusCode);
    }

    [Fact]
    public async Task A_large_expense_waits_for_the_auditor()
    {
        await using var h = new WebHost();
        var order = await OrderWith(h, "Ana boru değişecek");
        await using var db = h.Db();
        var quote = await h.Get<OrderService>().AddQuoteAsync(h.SiteId, order, await db.Vendors.Select(v => v.Id).FirstAsync(), Money.FromLira(48_000), "", "yonetici");
        var manager = await h.SignedIn();
        var page = $"/panel/isler/{order}";
        Assert.Contains("Denetçi de onaylayınca", await manager.Do(page, page + "?handler=Spend", ("quoteId", quote.ToString(System.Globalization.CultureInfo.InvariantCulture))), StringComparison.Ordinal);
        Assert.Equal(0, await db.Expenses.CountAsync());
        var p = await db.Proposals.AsNoTracking().SingleAsync(x => x.Kind == ProposalKind.Spend);
        var id = ("proposalId", p.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Contains("zaten onayladınız", await manager.Do("/panel/onaylar", "/panel/onaylar?handler=Approve", id, ("hash", p.ContentHash)), StringComparison.Ordinal);
        var auditor = await h.SignedIn("denetci");
        Assert.Contains("güncel değil", await auditor.Do("/panel/onaylar", "/panel/onaylar?handler=Approve", id, ("hash", new string('0', 64))), StringComparison.Ordinal);
        Assert.Equal(0, await db.Expenses.CountAsync());
        Assert.Contains("Onaylandı ve uygulandı", await auditor.Do("/panel/onaylar", "/panel/onaylar?handler=Approve", id, ("hash", p.ContentHash)), StringComparison.Ordinal);
        Assert.Equal(48_000m, (await db.Expenses.SingleAsync()).Amount.Lira);
    }

    [Fact]
    public async Task The_round_proposes_and_a_person_decides()
    {
        await using var h = new WebHost();
        var c = await h.SignedIn();
        await h.Get<TriageAgent>().RunAsync(h.SiteId);
        Assert.Contains("yeni öneri var", await c.Do("/panel/onaylar", "/panel/onaylar?handler=Round"), StringComparison.Ordinal);
        await using var db = h.Db();
        var reminder = await db.Proposals.AsNoTracking().FirstAsync(p => p.Kind == ProposalKind.Reminder);
        var id = ("proposalId", reminder.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var html = await c.Do("/panel/onaylar", "/panel/onaylar?handler=Approve", id, ("hash", reminder.ContentHash));
        Assert.Contains("Göndermeniz için hazır metinler", html, StringComparison.Ordinal);
        var other = await db.Proposals.AsNoTracking().FirstAsync(p => p.State == ProposalState.Pending);
        Assert.Contains("reddedildi", await c.Do("/panel/onaylar", "/panel/onaylar?handler=Reject", ("proposalId", other.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))), StringComparison.Ordinal);
        Assert.Contains("Duyuru öneri olarak eklendi", await c.Do("/panel/onaylar", "/panel/onaylar?handler=Announce", ("title", "Su kesintisi"), ("body", "Yarın 10:00-12:00 arasında su kesilecek.")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dues_payments_and_reminders_work_from_the_page()
    {
        await using var h = new WebHost();
        var c = await h.SignedIn();
        var issue = new[] { ("period", "2027-01"), ("title", "Aidat"), ("amount", "1.400"), ("dueDate", "2027-01-15") };
        Assert.Contains("20 daireye borç yazıldı", await c.Do("/panel/aidat", "/panel/aidat?handler=Issue", issue), StringComparison.Ordinal);
        Assert.Contains("yeni kayıt yok", await c.Do("/panel/aidat", "/panel/aidat?handler=Issue", issue), StringComparison.Ordinal);
        var page = $"/panel/aidat/{h.Unit("B-3")}";
        Assert.Contains("Hatırlatma metni hazır", await c.Do(page, page + "?handler=Remind"), StringComparison.Ordinal);
        Assert.Contains("1.250,00 TL ödeme kaydedildi", await c.Do(page, page + "?handler=Pay", ("amount", "1250"), ("date", "2026-12-20")), StringComparison.Ordinal);
        Assert.Contains("gelecekte olamaz", await c.Do(page, page + "?handler=Pay", ("amount", "1250"), ("date", "2026-12-25")), StringComparison.Ordinal);
        Assert.Contains("okunamayan bir değer", await c.Do(page, page + "?handler=Pay", ("amount", "1250"), ("date", "dün")), StringComparison.Ordinal);
    }

    private static async Task<string> Upload(HttpClient c, byte[] file)
    {
        using var form = new MultipartFormDataContent
        {
            { new StringContent(await c.Token("/panel/banka")), "__RequestVerificationToken" },
            { new ByteArrayContent(file), "file", "ekstre.csv" },
        };
        var r = await c.PostAsync("/panel/banka?handler=Upload", form);
        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        return await c.Html("/panel/banka");
    }

    [Theory]
    [InlineData(65001)]
    [InlineData(1254)]
    [InlineData(1200)]
    public async Task A_statement_is_read_in_the_encodings_banks_use(int codePage)
    {
        await using var h = new WebHost();
        var c = await h.SignedIn();
        const string csv = "Tarih;Tutar;Gönderen;IBAN;Açıklama;Referans\r\n10.12.2026;1.250,00;ŞULE TAŞ;TR330006100519786457841326;B Blok D:10 aralık aidatı;R1\r\n11.12.2026;900,00;BİRİ;;havale;R2\r\n";
        var encoding = codePage == 1254 ? CodePagesEncodingProvider.Instance.GetEncoding(1254)! : Encoding.GetEncoding(codePage);
        var html = await Upload(c, [.. codePage == 1200 ? encoding.GetPreamble() : [], .. encoding.GetBytes(csv)]);
        Assert.Contains("2 yeni hareket", html, StringComparison.Ordinal);
        Assert.Contains("ŞULE TAŞ", html, StringComparison.Ordinal);
        Assert.DoesNotContain("TR3300061005", html, StringComparison.Ordinal);
        Assert.Contains("2 hareket zaten kayıtlıydı", await Upload(c, [.. codePage == 1200 ? encoding.GetPreamble() : [], .. encoding.GetBytes(csv)]), StringComparison.Ordinal);
        await using var db = h.Db();
        var open = await db.Transactions.AsNoTracking().SingleAsync(t => t.Reference == "R2");
        var id = ("transactionId", open.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Contains("Ödeme daireye yazıldı", await c.Do("/panel/banka", "/panel/banka?handler=Confirm", id, ("flat", " a-6 ")), StringComparison.Ordinal);
        Assert.Equal(h.Unit("A-6"), (await db.Transactions.AsNoTracking().SingleAsync(t => t.Reference == "R2")).UnitId);
        Assert.Contains("Karar geri alındı", await c.Do("/panel/banka", "/panel/banka?handler=Undo", id), StringComparison.Ordinal);
        Assert.Contains("Bu kodla bir daire yok", await c.Do("/panel/banka", "/panel/banka?handler=Confirm", id, ("flat", "Z-99")), StringComparison.Ordinal);
        Assert.Contains("Bu kodla bir daire yok", await c.Do("/panel/banka", "/panel/banka?handler=Confirm", id), StringComparison.Ordinal);
        Assert.Contains("aidat dışı", await c.Do("/panel/banka", "/panel/banka?handler=Ignore", id), StringComparison.Ordinal);
    }

    /// <summary>With a thousand flats and two hundred open rows the page carried two hundred thousand options.</summary>
    [Fact]
    public async Task The_bank_page_of_a_large_site_stays_small()
    {
        await using var h = new WebHost();
        var c = await h.SignedIn();
        await using var db = h.Db();
        for (var no = 100; no < 700; no++) db.Units.Add(new Unit { SiteId = h.SiteId, Block = "Z", No = no });
        for (var i = 0; i < 200; i++) db.Transactions.Add(new BankTransaction { SiteId = h.SiteId, Reference = $"X{i}", Date = new DateOnly(2026, 12, 1), Amount = new Money(100), Sender = "KİŞİ", Description = "havale", State = TransactionState.New, Reasons = "" });
        await db.SaveChangesAsync();
        var html = await c.Html("/panel/banka");
        Assert.Equal(200, html.Split("handler=Confirm").Length - 1);
        Assert.InRange(html.Length, 10_000, 400_000);
    }

    [Fact]
    public async Task The_sample_statement_of_the_demo_shows_every_outcome()
    {
        await using var h = new WebHost();
        var c = await h.SignedIn();
        var html = await Upload(c, await (await c.GetAsync("/panel/banka?handler=Sample")).Content.ReadAsByteArrayAsync());
        Assert.Contains("7 yeni hareket: 3 kendiliğinden eşleşti, 1 öneri.", html, StringComparison.Ordinal);
        await using var empty = new WebHost(demo: false);
        Assert.Equal(HttpStatusCode.NotFound, (await (await empty.SignedIn()).GetAsync("/panel/banka?handler=Sample")).StatusCode);
    }

    [Fact]
    public async Task A_spreadsheet_or_an_oversized_file_is_refused()
    {
        await using var h = new WebHost();
        var c = await h.SignedIn();
        Assert.Contains("Bu dosya CSV değil", await Upload(c, [(byte)'P', (byte)'K', 3, 4, 0, 0]), StringComparison.Ordinal);
        Assert.Contains("4 MB", await Upload(c, new byte[BankModel.MaxFileBytes + 1]), StringComparison.Ordinal);
        Assert.Contains("Ekstre okunamadı", await Upload(c, "merhaba"u8.ToArray()), StringComparison.Ordinal);
        Assert.Contains("Önce bir CSV", await Upload(c, []), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_report_and_the_record_chain_are_on_their_pages()
    {
        await using var h = new WebHost();
        var c = await h.SignedIn();
        var html = await c.Do("/panel/rapor", "/panel/rapor", ("period", "2026-12"));
        Assert.Contains("Aralık 2026 döneminde", html, StringComparison.Ordinal);
        Assert.Contains("Dönem henüz bitmedi; sayılar 21.12.2026 itibarıyladır.", html, StringComparison.Ordinal);
        Assert.Contains("Dönem henüz başlamadı", await c.Do("/panel/rapor", "/panel/rapor", ("period", "2027-01")), StringComparison.Ordinal);
        Assert.Contains("Dönem yyyy-AA", await c.Do("/panel/rapor", "/panel/rapor", ("period", "aralık")), StringComparison.Ordinal);
        var log = await c.Html("/panel/kayitlar");
        Assert.Contains("hepsi yerinde ve değişmemiş", log, StringComparison.Ordinal);
        Assert.Contains("<td>Rapor yazıldı</td>", log, StringComparison.Ordinal);
        Assert.Contains("dönem: 2026-12, metin: şablon, özet: ", WebUtility.HtmlDecode(log), StringComparison.Ordinal);
        Assert.DoesNotContain("{\"", WebUtility.HtmlDecode(log), StringComparison.Ordinal);
        Assert.Contains("<dt>Daire sayısı</dt>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("daire sayisi", html, StringComparison.Ordinal);
        var lines = (await (await c.GetAsync("/panel/kayitlar?handler=Download")).Content.ReadAsStringAsync()).Trim().Split('\n');
        await using var db = h.Db();
        Assert.Equal(await db.Audit.CountAsync(), lines.Length);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER audit_no_update; UPDATE Audit SET Actor = 'baskasi' WHERE Seq = 3");
        Assert.Contains("3. satırda bozuk", await c.Html("/panel/kayitlar"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Settings_that_are_half_stored_say_which_half()
    {
        await using var h = new WebHost();
        var c = await h.SignedIn();
        const string page = "/panel/site", go = "/panel/site?handler=Settings";
        Assert.Contains("denetçinin onayını bekliyor", await c.Do(page, go, ("name", "Gül Apartmanı"), ("fee", "5"), ("limit", "900.000"), ("budget", "9.000.000")), StringComparison.Ordinal);
        var html = await c.Do(page, go, ("name", "Gül Apartmanı"), ("fee", "2,5"), ("limit", "1.000"), ("budget", "2.000"));
        Assert.Contains("gecikme tazminatı kaydedildi, harcama yetkisi değişmedi", html, StringComparison.Ordinal);
        await using var db = h.Db();
        Assert.Equal(0.025m, await DuesService.CurrentRateAsync(db, h.SiteId));
    }

    [Theory]
    [InlineData("{\"payment\":51,\"unit\":9,\"kurus\":125000,\"date\":\"2026-12-22\"}", "ödeme: #51, daire: A-9, tutar: 1.250,00 TL, tarih: 22.12.2026")]
    [InlineData("{\"order\":3,\"from\":\"Open\",\"to\":\"InProgress\"}", "iş: #3, önce: Açık, sonra: Çalışılıyor")]
    [InlineData("{\"fee\":0.025,\"before\":0.05}", "aylık tazminat: %2,5, önce: %5")]
    [InlineData("{\"proposal\":12,\"kind\":\"ChangeLimits\",\"hash\":\"b029dc0d658cfc6f53482b\"}", "öneri: #12, tür: Harcama sınırı, özet: b029dc0d658c")]
    [InlineData("{\"proposal\":12,\"before\":{\"limit\":1000000,\"budget\":10000000},\"after\":{\"limit\":5000000,\"budget\":50000000}}", "öneri: #12, önce: (tek onay sınırı: 10.000,00 TL, aylık bütçe: 100.000,00 TL), sonra: (tek onay sınırı: 50.000,00 TL, aylık bütçe: 500.000,00 TL)")]
    [InlineData("{\"message\":4,\"unit\":2,\"emergency\":null}", "bildirim: #4, daire: #2")]
    [InlineData("{\"vendor\":1,\"active\":false}", "usta: #1, kullanımda: hayır")]
    [InlineData("{}", "")]
    [InlineData("bozuk", "bozuk")]
    public void The_details_of_an_entry_are_told_in_words(string json, string expected) =>
        Assert.Equal(expected, Labels.OfDetails(json, (field, id) => field == "unit" && id == 9 ? "A-9" : null));

    [Fact]
    public void Every_field_that_is_recorded_and_every_fact_has_a_word()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "AgentKit.slnx"))) root = root.Parent!;
        var calls = Directory.EnumerateDirectories(Path.Combine(root.FullName, "src"), "Nobetci.*").SelectMany(d => Directory.EnumerateFiles(d, "*.cs", SearchOption.AllDirectories))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"AuditAsync\(""[a-z.]+"", new \{(.*?)\}, ct\)", RegexOptions.Singleline).Select(m => m.Groups[1].Value)).ToList();
        Assert.True(calls.Count > 25);
        var fields = calls.SelectMany(c => c.Replace("new {", "", StringComparison.Ordinal).Split([',', '}'])).Select(p => p.Split('=')[0].Trim().Split('.')[^1].Trim()).Where(p => Regex.IsMatch(p, "^[A-Za-z]+$")).Distinct();
        Assert.All(fields, f => Assert.False(Labels.OfDetails($"{{\"{f}\":\"x\"}}").StartsWith(f.ToLowerInvariant() + ":", StringComparison.Ordinal) && f is not "site", f));
        Assert.All(new[] { "donem", "tarih", "daire_sayisi", "en_cok_konu_sayisi", "ay_sonucu" }, k => Assert.NotEqual(k, Labels.OfFact(k)));
    }

    [Fact]
    public void Every_action_that_is_recorded_has_a_name_for_the_reader()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "AgentKit.slnx"))) root = root.Parent!;
        var actions = Directory.EnumerateDirectories(Path.Combine(root.FullName, "src"), "Nobetci.*")
            .SelectMany(d => Directory.EnumerateFiles(d, "*.cs", SearchOption.AllDirectories))
            .SelectMany(f => System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(f), "AuditAsync\\(\"([a-z.]+)\"").Select(m => m.Groups[1].Value)).Distinct().ToList();
        Assert.True(actions.Count > 30, $"{actions.Count} işlem bulundu");
        Assert.DoesNotContain(actions, a => Labels.OfAction(a) == a);
    }

    [Fact]
    public async Task A_new_site_is_set_up_from_the_page()
    {
        await using var h = new WebHost(demo: false);
        var c = await h.SignedIn();
        Assert.Contains("Henüz daire yok", await c.Html("/panel"), StringComparison.Ordinal);
        const string page = "/panel/site";
        Assert.Contains("6 daire eklendi", await c.Do(page, page + "?handler=Block", ("block", "a"), ("floors", "3"), ("perFloor", "2")), StringComparison.Ordinal);
        Assert.Contains("zaten var", await c.Do(page, page + "?handler=Block", ("block", "A"), ("floors", "1"), ("perFloor", "1")), StringComparison.Ordinal);
        Assert.Contains("her bloğun adı", await c.Do(page, page + "?handler=Block", ("block", ""), ("floors", "1"), ("perFloor", "1")), StringComparison.Ordinal);
        Assert.Contains("Ayarlar kaydedildi", await c.Do(page, page + "?handler=Settings", ("name", "Gül Apartmanı"), ("fee", "2,5"), ("limit", "5.000"), ("budget", "60.000,00")), StringComparison.Ordinal);
        Assert.Contains("634 sayılı", await c.Do(page, page + "?handler=Settings", ("name", "Gül Apartmanı"), ("fee", "7"), ("limit", "5.000"), ("budget", "60.000")), StringComparison.Ordinal);
        Assert.Contains("Usta eklendi", await c.Do(page, page + "?handler=Vendor", ("name", "Pınar Tesisat"), ("category", "Water")), StringComparison.Ordinal);
        var unit = ("unitId", h.Unit("A-2").ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Contains("Kişi eklendi", await c.Do(page, page + "?handler=Resident", unit, ("name", "Deniz Ak"), ("phone", "0555 000 00 00"), ("isOwner", "true")), StringComparison.Ordinal);
        Assert.Contains("yalnız rakam", await c.Do(page, page + "?handler=Resident", unit, ("name", "Deniz Ak"), ("phone", "beş yüz")), StringComparison.Ordinal);

        var codes = WebUtility.HtmlDecode(await (await c.Submit(page, page + "?handler=Codes")).Content.ReadAsStringAsync());
        var code = Regex.Match(codes, "A-2</span> <strong class=\"code\">([A-Z0-9-]{9})<").Groups[1].Value;
        Assert.Equal(9, code.Length);
        Assert.DoesNotContain(code, await c.Html(page), StringComparison.Ordinal);
        Assert.Contains("Kodu olmayan daire yok", await c.Do(page, page + "?handler=Codes"), StringComparison.Ordinal);
        var sent = await h.Client().Submit("/", "/", ("Block", "A"), ("No", "2"), ("Code", code.ToLowerInvariant().Replace("-", " ", StringComparison.Ordinal)), ("Message", "Zil çalışmıyor"));
        Assert.Contains("Bildiriminiz alındı", WebUtility.HtmlDecode(await sent.Content.ReadAsStringAsync()), StringComparison.Ordinal);

        await using var db = h.Db();
        Assert.Equal(0.025m, await DuesService.CurrentRateAsync(db, h.SiteId));
        Assert.Equal(5_000m, (await db.Sites.AsNoTracking().SingleAsync()).SingleApprovalLimit.Lira);
        var person = ("residentId", (await db.Residents.AsNoTracking().SingleAsync()).Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Contains("onay kutusunu", await c.Do(page, page + "?handler=Erase", person), StringComparison.Ordinal);
        Assert.Contains("Kişi silindi", await c.Do(page, page + "?handler=Erase", person, ("sure", "true")), StringComparison.Ordinal);
        Assert.Equal(PrivacyService.Erased, (await db.Messages.AsNoTracking().SingleAsync()).Text);
    }
}

public class WatchAndSecretTests
{
    [Fact]
    public async Task The_morning_round_runs_once_a_day()
    {
        await using var h = new WebHost();
        var watch = h.Get<Watch>();
        await watch.StepAsync();
        await watch.StepAsync();
        await using var db = h.Db();
        Assert.Equal(3, await db.Jobs.CountAsync());
        Assert.All(await db.Jobs.AsNoTracking().ToListAsync(), j => Assert.NotNull(j.FinishedAtUtc));
        Assert.True(await db.Proposals.AnyAsync());
        h.Time.Advance(TimeSpan.FromHours(19));
        Assert.Equal(6, Deadlines.ToLocal(h.Time.GetUtcNow()).Hour);
        await watch.StepAsync();
        Assert.Equal(3, await db.Jobs.CountAsync());
        h.Time.Advance(TimeSpan.FromHours(1));
        await watch.StepAsync();
        Assert.Equal(6, await db.Jobs.CountAsync());
    }

    [Fact]
    public async Task Late_orders_are_marked_without_anyone_looking()
    {
        await using var h = new WebHost();
        var sent = await h.Get<OrderService>().ReceiveAsync(h.SiteId, h.Unit("A-1"), "kazan dairesinde duman var");
        h.Time.Advance(TimeSpan.FromMinutes(31));
        await h.Get<Watch>().StepAsync();
        await using var db = h.Db();
        Assert.NotNull((await db.Orders.SingleAsync(o => o.Id == sent.OrderId)).BreachedAtUtc);
    }

    [Fact]
    public void A_secret_verifies_against_its_own_hash_only()
    {
        var hash = SecretHash.Create("doğru");
        Assert.NotEqual(hash, SecretHash.Create("doğru"));
        Assert.True(SecretHash.Verify("doğru", hash));
        Assert.False(SecretHash.Verify("dogru", hash));
        Assert.False(SecretHash.Verify(null, hash));
        foreach (var broken in new[] { null, "", "doğru", "pbkdf2$1$AAAA$AAAA", "pbkdf2$210000$!!$!!", hash[..^4] }) Assert.False(SecretHash.Verify("doğru", broken));
    }

    [Fact]
    public void Each_use_gets_its_own_key_and_the_key_file_is_reused()
    {
        var dir = Directory.CreateTempSubdirectory("nobetci-key-").FullName;
        try
        {
            var (a, fromFile) = MasterKey.Load(null, dir);
            Assert.True(fromFile);
            Assert.Equal(a.For("audit"), MasterKey.Load("", dir).Key.For("audit"));
            Assert.NotEqual(a.For("audit"), a.For("iban"));
            Assert.Throws<ArgumentException>(() => MasterKey.Load(Convert.ToBase64String(new byte[8]), dir));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData("yonetici")]
    [InlineData("yonetici:patron:pbkdf2$x")]
    [InlineData("yonetici:manager:duz-parola")]
    [InlineData("yonetici:7:pbkdf2$x")]
    [InlineData("ajan:manager:pbkdf2$x")]
    [InlineData("sistem:auditor:pbkdf2$x")]
    [InlineData("ali:manager:pbkdf2$x;Ali:auditor:pbkdf2$y")]
    public void A_wrong_user_list_stops_the_start(string text) => Assert.Throws<InvalidOperationException>(() => PanelUsers.Parse(text));

    [Fact]
    public async Task The_daily_token_budget_stops_the_model_until_the_next_day()
    {
        var time = new FakeTimeProvider(SiteFixture.Start);
        var chat = new ScriptedChat().Say(new string('a', 400)).Say("b");
        using var client = new DailyBudgetClient(chat, time, 50);
        await client.GetResponseAsync("merhaba");
        await Assert.ThrowsAnyAsync<Exception>(() => client.GetResponseAsync("merhaba"));
        Assert.Single(chat.Seen);
        time.Advance(TimeSpan.FromDays(1));
        Assert.Equal("b", (await client.GetResponseAsync("merhaba")).Text);
    }

    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7")]
    [InlineData("::ffff:203.0.113.7", "203.0.113.7")]
    [InlineData("2001:db8:1:2:aaaa::1", "2001:db8:1:2::/64")]
    public void Visitors_are_counted_by_network(string ip, string key) => Assert.Equal(key, ClientAddress.Key(IPAddress.Parse(ip)));

    [Theory]
    [InlineData("abcd efgh", "ABCD-EFGH")]
    [InlineData("ABCD-EFGH", "ABCD-EFGH")]
    [InlineData("  abcdefgh ", "ABCD-EFGH")]
    [InlineData(null, "")]
    public void Codes_are_read_the_way_people_type_them(string? typed, string code) => Assert.Equal(code, AccessCodes.Normalize(typed));
}
