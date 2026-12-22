using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Nobetci.Agent;
using Nobetci.Core;
using Omer.AgentKit;
using Omer.Web;

namespace Nobetci.Web;

/// <summary>What is decided while the application is built and told once it starts.</summary>
public sealed record StartFacts(bool Demo, string DemoCode, bool KeyFromFile, string? DemoNotice);

/// <summary>The whole application, apart from the server it runs on.</summary>
public static class NobetciApp
{
    /// <param name="change">Runs last, before the application is built: a test or the browser demo replaces the server here.</param>
    public static WebApplication Create(WebApplicationOptions options, Action<WebApplicationBuilder>? change = null)
    {
        var builder = WebApplication.CreateBuilder(options);
        var config = builder.Configuration;
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = 5 * 1024 * 1024;
        });

        var databasePath = config["NOBETCI_DB"] ?? "data/nobetci.db";
        var dataDirectory = Path.GetDirectoryName(Path.GetFullPath(databasePath))!;
        Directory.CreateDirectory(dataDirectory);
        var demo = config["NOBETCI_DEMO"] == "1";
        // A key that lies next to the database protects nothing from whoever can write to the database.
        if (string.IsNullOrWhiteSpace(config["NOBETCI_KEY"]) && !demo && builder.Environment.IsProduction())
            throw new InvalidOperationException("NOBETCI_KEY tanımlı değil. Denetim izi ancak anahtar veritabanından ayrı durursa korur. 'dotnet Nobetci.Web.dll new-key' ile bir anahtar üretip ortam değişkeni olarak verin ve ayrı bir yerde saklayın.");
        var (master, keyFromFile) = MasterKey.Load(config["NOBETCI_KEY"], dataDirectory);
        var jobs = config["NOBETCI_JOBS"] != "off";
        var users = PanelUsers.Parse(config["NOBETCI_USERS"]);
        string? demoNotice = null;
        var demoCode = config["NOBETCI_DEMO_CODE"] is { Length: > 0 } given ? AccessCodes.Normalize(given) : AccessCodes.New();
        if (demo && users.Count == 0)
        {
            var (manager, auditor) = (Demo.RandomPassword(), Demo.RandomPassword());
            users = new PanelUsers([new PanelUser("yonetici", PanelRole.Manager, SecretHash.Create(manager)), new PanelUser("denetci", PanelRole.Auditor, SecretHash.Create(auditor))]);
            demoNotice = $"DENEME KURULUMU, parolalar yalnız bu çalıştırma için: yonetici / {manager} , denetci / {auditor}";
        }

        var proxy = ReverseProxy.Read(builder.Configuration, "NOBETCI_TRUSTED_PROXIES");
        proxy.AddTo(builder.Services);
        if (config["NOBETCI_KEYS_DIR"] is { Length: > 0 } keysDir)
            builder.Services.AddDataProtection().SetApplicationName("nobetci").PersistKeysToFileSystem(Directory.CreateDirectory(keysDir));

        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<Func<NobetciDb>>(_ =>
        {
            var options = new DbContextOptionsBuilder<NobetciDb>().UseSqlite($"Data Source={Path.GetFullPath(databasePath)};Default Timeout=30").Options;
            return () => new NobetciDb(options);
        });
        builder.Services.AddSingleton(new AuditChain(master.For("audit")));
        builder.Services.AddSingleton(new SenderKeys(master.For("iban")));
        builder.Services.AddSingleton(users);
        builder.Services.AddSingleton(new SiteContext { Demo = demo });
        builder.Services.AddSingleton<NobetciStore>();
        builder.Services.AddSingleton<OrderService>();
        builder.Services.AddSingleton<DuesService>();
        builder.Services.AddSingleton<BankService>();
        builder.Services.AddSingleton<ProposalService>();
        builder.Services.AddSingleton<PrivacyService>();
        builder.Services.AddSingleton<SiteService>();
        builder.Services.AddSingleton<AttemptGuard>();
        builder.Services.AddSingleton(sp =>
        {
            if (string.Equals(config["NOBETCI_LLM"], "offline", StringComparison.OrdinalIgnoreCase) || !Providers.DefaultChain().Any(p => p.IsConfigured)) return new Models(null, null);
            var perDay = long.TryParse(config["NOBETCI_DAILY_TOKENS"], out var t) && t > 0 ? t : 300_000;
            var plain = new DailyBudgetClient(AgentKit.Create(new AgentKitOptions { EnableFunctionInvocation = false }).Chat, sp.GetRequiredService<TimeProvider>(), perDay);
            return new Models(plain, new ChatClientBuilder(plain).UseFunctionInvocation(configure: f => f.MaximumIterationsPerRequest = 20).Build());
        });
        builder.Services.AddSingleton(sp => new TriageAgent(sp.GetRequiredService<Models>().Plain, sp.GetRequiredService<NobetciStore>(), sp.GetRequiredService<OrderService>()));
        builder.Services.AddSingleton(sp => new OperationsAgent(sp.GetRequiredService<Models>().WithTools, sp.GetRequiredService<NobetciStore>(), sp.GetRequiredService<ProposalService>()));
        builder.Services.AddSingleton(sp => new ReportWriter(sp.GetRequiredService<Models>().Plain, sp.GetRequiredService<NobetciStore>()));
        builder.Services.AddSingleton<Watch>();
        if (jobs) builder.Services.AddHostedService(sp => sp.GetRequiredService<Watch>());

        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
        {
            o.LoginPath = "/panel/giris";
            o.AccessDeniedPath = "/panel/giris";
            o.Cookie.Name = "nobetci_panel";
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            o.ExpireTimeSpan = TimeSpan.FromHours(8);
            o.SlidingExpiration = true;
            // A user removed from the configuration, or given another role or password, loses the session at the next request.
            o.Events.OnValidatePrincipal = async c =>
            {
                var user = c.HttpContext.RequestServices.GetRequiredService<PanelUsers>().Find(c.Principal?.Identity?.Name);
                if (user is not null && c.Principal!.IsInRole(user.Role.ToString()) && c.Principal.FindFirst(PanelUsers.StampClaim)?.Value == PanelUsers.StampOf(user)) return;
                c.RejectPrincipal();
                await Microsoft.AspNetCore.Authentication.AuthenticationHttpContextExtensions.SignOutAsync(c.HttpContext, CookieAuthenticationDefaults.AuthenticationScheme);
            };
        });
        builder.Services.AddAuthorization();
        builder.Services.AddRazorPages(o =>
        {
            o.Conventions.AuthorizeFolder("/Panel");
            o.Conventions.AllowAnonymousToPage("/Panel/Login");
        });
        builder.Services.AddAntiforgery(o =>
        {
            o.Cookie.Name = "nobetci_af";
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Strict;
        });

        builder.Services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.OnRejected = async (c, ct) =>
            {
                c.HttpContext.Response.ContentType = "text/plain; charset=utf-8";
                await c.HttpContext.Response.WriteAsync("Çok fazla istek geldi. Bir dakika sonra yeniden deneyin. Acil durumda 112'yi arayın.", ct);
            };
            static string Ip(HttpContext c) => ClientAddress.Key(c.Connection.RemoteIpAddress);
            o.GlobalLimiter = PartitionedRateLimiter.CreateChained(
                PartitionedRateLimiter.Create<HttpContext, string>(c => RateLimitPartition.GetFixedWindowLimiter(Ip(c), _ => new FixedWindowRateLimiterOptions { PermitLimit = 300, Window = TimeSpan.FromMinutes(1) })),
                PartitionedRateLimiter.Create<HttpContext, string>(c => IsPublicForm(c)
                    ? RateLimitPartition.GetFixedWindowLimiter("form:" + Ip(c), _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) })
                    : RateLimitPartition.GetNoLimiter("")),
                PartitionedRateLimiter.Create<HttpContext, string>(c => IsPublicForm(c) && c.Connection.RemoteIpAddress is { AddressFamily: System.Net.Sockets.AddressFamily.InterNetworkV6, IsIPv4MappedToIPv6: false } v6
                    ? RateLimitPartition.GetFixedWindowLimiter("form:" + ClientAddress.Site(v6), _ => new FixedWindowRateLimiterOptions { PermitLimit = 40, Window = TimeSpan.FromMinutes(1) })
                    : RateLimitPartition.GetNoLimiter("")),
                // Checking a password or a code costs a tenth of a second on purpose. A crowd waits in line instead of taking every core.
                PartitionedRateLimiter.Create<HttpContext, string>(c => IsPublicForm(c)
                    ? RateLimitPartition.GetConcurrencyLimiter("hash", _ => new ConcurrencyLimiterOptions { PermitLimit = Math.Max(2, Environment.ProcessorCount), QueueLimit = 100 })
                    : RateLimitPartition.GetNoLimiter("")));
            static bool IsPublicForm(HttpContext c) => HttpMethods.IsPost(c.Request.Method) &&
                (!c.Request.Path.StartsWithSegments("/panel", StringComparison.OrdinalIgnoreCase) || c.Request.Path.StartsWithSegments("/panel/giris", StringComparison.OrdinalIgnoreCase));
        });

        builder.Services.AddSingleton(new StartFacts(demo, demoCode, keyFromFile, demoNotice));
        change?.Invoke(builder);

        var app = builder.Build();
        proxy.UseIn(app, cookies: true);
        app.UseExceptionHandler("/hata");
        app.UseStatusCodePagesWithReExecute("/hata", "?kod={0}");
        app.Use(async (ctx, next) =>
        {
            var h = ctx.Response.Headers;
            h.XContentTypeOptions = "nosniff";
            h.XFrameOptions = "DENY";
            h["Referrer-Policy"] = "no-referrer";
            h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
            h["Cross-Origin-Opener-Policy"] = "same-origin";
            h.ContentSecurityPolicy = "default-src 'none'; style-src 'self'; font-src 'self'; img-src 'self' data:; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";
            if (ctx.Request.Path.StartsWithSegments("/panel", StringComparison.OrdinalIgnoreCase)) h.CacheControl = "no-store";
            await next();
        });
        if (!app.Environment.IsDevelopment()) app.UseHsts();
        app.Use((ctx, next) =>
        {
            // Only the bank page takes a file; everywhere else a form is a few kilobytes.
            if (!ctx.Request.Path.StartsWithSegments("/panel/banka", StringComparison.OrdinalIgnoreCase) && ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
                size.MaxRequestBodySize = 64 * 1024;
            return next();
        });
        app.UseRateLimiter();
        app.UseStaticFiles();
        app.UseAuthentication();
        app.UseAuthorization();

        app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
        app.MapRazorPages();
        return app;
    }

    /// <summary>Creates the tables, fills in the example site if asked, and says at startup what is not set up safely.</summary>
    public static async Task PrepareAsync(WebApplication web)
    {
        var facts = web.Services.GetRequiredService<StartFacts>();
        var users = web.Services.GetRequiredService<PanelUsers>();
        var store = web.Services.GetRequiredService<NobetciStore>();
        await using (var db = store.Read())
        {
            await db.CreateAsync();
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode = WAL");
        }
        if (facts.Demo) await Demo.SeedAsync(store, web.Services.GetRequiredService<OrderService>(), facts.DemoCode);
        await using (var db = store.Read())
        {
            var site = await db.Sites.AsNoTracking().OrderBy(s => s.Id).FirstOrDefaultAsync() ?? await store.WriteAsync("sistem", async w =>
            {
                var s = new Site { Name = OrderService.Plain(web.Configuration["NOBETCI_SITE_NAME"], 80) is { Length: > 1 } name ? name : "Sitemiz" };
                w.Db.Sites.Add(s);
                await w.Db.SaveChangesAsync();
                await w.AuditAsync("site.created", new { site = s.Id });
                return s;
            });
            var context = web.Services.GetRequiredService<SiteContext>();
            (context.Id, context.Name) = (site.Id, site.Name);
        }
        if (await store.FirstBrokenAuditRowAsync() is { } broken) web.Logger.LogError("Denetim izi {Seq}. satırda bozuk: kayıtlar uygulama dışında değiştirilmiş ya da silinmiş, veya NOBETCI_KEY farklı.", broken);
        if (facts.KeyFromFile) web.Logger.LogWarning("NOBETCI_KEY tanımlı değil; anahtar veritabanının yanındaki dosyada. Denetim izinin asıl korumasını sağlamak için anahtarı ortam değişkeniyle verin.");
        if (users.Count == 0) web.Logger.LogWarning("NOBETCI_USERS tanımlı değil: panele giriş kapalı. Parola özeti üretmek için: hash-password <parola>");
        if (facts.DemoNotice is not null) web.Logger.LogWarning("{Notice} , daire erişim kodu / {Code}", facts.DemoNotice, facts.DemoCode);
    }
}
