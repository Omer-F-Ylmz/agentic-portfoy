using System.Threading.RateLimiting;
using Esnaf.Core;
using Esnaf.Knowledge;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Omer.Web;

namespace Esnaf.Web;

/// <summary>The whole application, apart from the server it runs on.</summary>
public static class EsnafApp
{
    public const string LimitMessage = "Bu konuşma uzunluk sınırına ulaştı. Sayfayı yenileyip yeni bir konuşma başlatabilir ya da salonu arayabilirsiniz.";
    public const string DailyLimitMessage = "Asistan bugünlük yoğunluk sınırına ulaştı. Randevu için lütfen salonu arayın.";

    /// <param name="change">Runs last, before the application is built: a test or the browser demo replaces the server here.</param>
    public static WebApplication Create(WebApplicationOptions options, Action<WebApplicationBuilder>? change = null)
    {
        var builder = WebApplication.CreateBuilder(options);
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = 6 * 1024 * 1024;
        });

        builder.Services.Configure<EsnafWebOptions>(o =>
        {
            var c = builder.Configuration;
            o.DatabasePath = c["ESNAF_DB"] ?? o.DatabasePath;
            o.KnowledgePath = c["ESNAF_KNOWLEDGE_DB"] ?? o.KnowledgePath;
            o.SeedDocuments = c["ESNAF_SEED_DOCS"];
            o.AdminUser = c["ESNAF_ADMIN_USER"] ?? o.AdminUser;
            o.AdminPasswordHash = c["ESNAF_ADMIN_HASH"];
            if (int.TryParse(c["ESNAF_CHAT_PER_MINUTE"], out var perMin) && perMin > 0) o.ChatPerMinute = perMin;
            if (int.TryParse(c["ESNAF_CONVERSATIONS_PER_HOUR"], out var perHour) && perHour > 0) o.ConversationsPerHour = perHour;
            if (long.TryParse(c["ESNAF_DAILY_TOKENS"], out var daily) && daily > 0) o.DailyTokenBudget = daily;
        });

        var proxy = ReverseProxy.Read(builder.Configuration, "ESNAF_TRUSTED_PROXIES");
        proxy.AddTo(builder.Services);
        if (builder.Configuration["ESNAF_KEYS_DIR"] is { Length: > 0 } keysDir)
            builder.Services.AddDataProtection().SetApplicationName("esnaf").PersistKeysToFileSystem(Directory.CreateDirectory(keysDir));

        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<Func<EsnafDb>>(sp =>
        {
            var path = sp.GetRequiredService<IOptions<EsnafWebOptions>>().Value.DatabasePath;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var options = new DbContextOptionsBuilder<EsnafDb>().UseSqlite($"Data Source={path};Default Timeout=30").Options;
            return () => new EsnafDb(options);
        });
        builder.Services.AddSingleton<IEmbedder>(_ => new OnnxEmbedder(ModelStore.EnsureAsync().GetAwaiter().GetResult()));
        builder.Services.AddSingleton(sp =>
        {
            var path = sp.GetRequiredService<IOptions<EsnafWebOptions>>().Value.KnowledgePath;
            var cs = path.StartsWith("file:", StringComparison.Ordinal) ? $"Data Source={path}" : $"Data Source={Path.GetFullPath(path)}";
            if (!path.StartsWith("file:", StringComparison.Ordinal)) Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            return new KnowledgeService(new KnowledgeBase(cs, sp.GetRequiredService<IEmbedder>()));
        });
        builder.Services.AddSingleton<IChatClient>(sp =>
        {
            var offline = string.Equals(builder.Configuration["ESNAF_LLM"], "offline", StringComparison.OrdinalIgnoreCase);
            return Assistant(offline ? [] : Omer.AgentKit.Providers.DefaultChain(), sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILoggerFactory>().CreateLogger("Esnaf.Web"));
        });
        builder.Services.AddSingleton<ConversationStore>();
        builder.Services.AddSingleton<Esnaf.Agent.VerificationGuard>();
        builder.Services.AddSingleton<DailyTokenBudget>();
        builder.Services.AddSingleton<PrivacyService>();
        builder.Services.AddHostedService<RetentionWorker>();
        builder.Services.Configure<Microsoft.AspNetCore.Routing.RouteHandlerOptions>(o => o.ThrowOnBadRequest = false);

        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
        {
            o.LoginPath = "/admin/login";
            o.LogoutPath = "/admin/logout";
            o.Cookie.Name = "esnaf_admin";
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            o.ExpireTimeSpan = TimeSpan.FromHours(8);
            o.SlidingExpiration = true;
        });
        builder.Services.AddAuthorization();
        builder.Services.AddRazorPages(o =>
        {
            o.Conventions.AuthorizeFolder("/Admin");
            o.Conventions.AllowAnonymousToPage("/Admin/Login");
        });
        builder.Services.AddAntiforgery(o =>
        {
            o.Cookie.Name = "esnaf_af";
            o.Cookie.SameSite = SameSiteMode.Strict;
        });

        builder.Services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            static string Ip(HttpContext c) => ClientAddress.Key(c.Connection.RemoteIpAddress);
            o.GlobalLimiter = PartitionedRateLimiter.CreateChained(
                PartitionedRateLimiter.Create<HttpContext, string>(c =>
                    RateLimitPartition.GetFixedWindowLimiter(Ip(c), _ => new FixedWindowRateLimiterOptions { PermitLimit = 300, Window = TimeSpan.FromMinutes(1) })),
                PartitionedRateLimiter.Create<HttpContext, string>(c =>
                    HttpMethods.IsPost(c.Request.Method) && c.Request.Path.StartsWithSegments("/admin/login", StringComparison.OrdinalIgnoreCase)
                        ? RateLimitPartition.GetFixedWindowLimiter("login:" + Ip(c), _ => new FixedWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(1) })
                        : RateLimitPartition.GetNoLimiter("")));
            o.AddPolicy("chat", c => RateLimitPartition.GetFixedWindowLimiter(Ip(c), _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = c.RequestServices.GetRequiredService<IOptions<EsnafWebOptions>>().Value.ChatPerMinute,
                Window = TimeSpan.FromMinutes(1)
            }));
        });

        change?.Invoke(builder);

        var app = builder.Build();
        proxy.UseIn(app, cookies: true);
        app.UseExceptionHandler(e => e.Run(async ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
            await ctx.Response.WriteAsJsonAsync(new { error = "Beklenmeyen bir hata oluştu." });
        }));
        // An answer without a body is a white page to whoever typed the address.
        app.UseStatusCodePages(c =>
        {
            c.HttpContext.Response.ContentType = "text/plain; charset=utf-8";
            return c.HttpContext.Response.WriteAsync(c.HttpContext.Response.StatusCode switch
            {
                StatusCodes.Status404NotFound => "Böyle bir sayfa yok. Adresi kontrol edin ya da salonun ana sayfasına dönün.",
                StatusCodes.Status429TooManyRequests => "Çok hızlı istek geldi. Bir dakika sonra yeniden deneyin.",
                _ => "Bu sayfa açılamadı. Geri dönüp yeniden deneyin.",
            });
        });

        app.Use(async (ctx, next) =>
        {
            var h = ctx.Response.Headers;
            h.XContentTypeOptions = "nosniff";
            h.XFrameOptions = "DENY";
            h["Referrer-Policy"] = "no-referrer";
            h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
            h.ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
            await next();
        });
        if (!app.Environment.IsDevelopment()) app.UseHsts();
        app.UseRateLimiter();
        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.UseAuthentication();
        app.UseAuthorization();

        app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

        app.MapPost("/api/chat", async (ChatRequest req, HttpContext http, ConversationStore store, IOptions<EsnafWebOptions> opt, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.Message)) return Results.BadRequest(new { error = "Mesaj boş olamaz." });
            if (req.Message.Length > Esnaf.Agent.EsnafAgent.MaxUserMessageLength) return Results.BadRequest(new { error = "Mesaj en fazla 1000 karakter olabilir." });
            if (await store.GetOrCreateAsync(req.ConversationId, ClientAddress.Key(http.Connection.RemoteIpAddress), ct) is not { } found)
                return Results.Json(new { error = "Çok fazla yeni konuşma açıldı. Lütfen daha sonra tekrar deneyin ya da salonu arayın." }, statusCode: StatusCodes.Status429TooManyRequests);
            var (id, conversation) = found;
            if (!await conversation.Gate.WaitAsync(TimeSpan.FromSeconds(1), ct)) return Results.Conflict(new { error = "Önceki mesaj hâlâ işleniyor." });
            try
            {
                if (conversation.Session.Turn >= opt.Value.MaxTurnsPerConversation)
                    return Results.Ok(new ChatResponseDto(id, LimitMessage, conversation.Session.HandedOff));
                var reply = await conversation.Agent.RespondAsync(req.Message.Trim(), ct);
                return Results.Ok(new ChatResponseDto(id, reply.VisitorText, conversation.Session.HandedOff, conversation.Session.Card));
            }
            catch (DailyBudgetException)
            {
                return Results.Ok(new ChatResponseDto(id, DailyLimitMessage, conversation.Session.HandedOff));
            }
            catch (Omer.AgentKit.BudgetExhaustedException)
            {
                return Results.Ok(new ChatResponseDto(id, LimitMessage, conversation.Session.HandedOff));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                app.Logger.LogWarning(ex, "Sohbet hatası");
                return Results.Ok(new ChatResponseDto(id, Esnaf.Agent.EsnafAgent.Busy, conversation.Session.HandedOff));
            }
            finally
            {
                conversation.Gate.Release();
            }
        }).RequireRateLimiting("chat").DisableAntiforgery();

        app.MapRazorPages();
        return app;
    }

    public static async Task PrepareAsync(WebApplication app)
    {
        await Startup.SeedAsync(app.Services, app.Services.GetRequiredService<IOptions<EsnafWebOptions>>().Value, app.Logger);
        if (app.Services.GetRequiredService<IOptions<EsnafWebOptions>>().Value.AdminPasswordHash is null)
            app.Logger.LogWarning("ESNAF_ADMIN_HASH tanımlı değil: yönetim paneline giriş kapalı. Üretmek için: dotnet run --project src/Esnaf.Web -- hash-password <parola>");
        // Chosen now, so that the owner reads in the log who will answer, and not a customer in the chat.
        _ = app.Services.GetRequiredService<IChatClient>();
    }

    /// <summary>The models of the chain with the rules behind them. Without a single key the rules answer alone.</summary>
    public static IChatClient Assistant(IReadOnlyList<Omer.AgentKit.LlmProvider> chain, TimeProvider time, ILogger log)
    {
        var rules = Esnaf.Agent.RuleChatClient.WithTools(time);
        if (!chain.Any(p => p.IsConfigured))
        {
            log.LogInformation("Dil modeli yok (anahtar tanımlı değil ya da ESNAF_LLM=offline): mesajları kurallar yanıtlıyor.");
            return rules;
        }
        var models = Omer.AgentKit.AgentKit.Create(new Omer.AgentKit.AgentKitOptions
        {
            Providers = chain,
            Patience = TimeSpan.FromSeconds(15),
            ProviderFailed = (name, ex) => log.LogWarning("LLM sağlayıcısı {Name} yanıt vermedi: {Error}", name, ex.GetType().Name + (ex is System.ClientModel.ClientResultException c ? " " + c.Status : "")),
        }).Chat;
        return new Esnaf.Agent.FallbackChatClient(models, rules, TimeSpan.FromSeconds(30), ex => log.LogWarning("Modeller yanıt vermedi, mesajı kurallar yanıtlıyor: {Error}", ex.GetType().Name));
    }
}

public sealed record ChatRequest(string? ConversationId, string Message);

/// <param name="Card">The summary that waits for a yes, or what was just done, in rows. The reply says the same in words.</param>
public sealed record ChatResponseDto(string ConversationId, string Reply, bool HandedOff, Esnaf.Agent.ReplyCard? Card = null);
