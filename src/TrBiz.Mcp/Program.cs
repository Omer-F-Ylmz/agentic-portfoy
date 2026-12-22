using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using ModelContextProtocol;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using Omer.Web;
using TrBiz.Core;
using TrBiz.Mcp;

if (args.Contains("--stdio"))
{
    var host = Host.CreateApplicationBuilder(args);
    host.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
    host.Services.AddTrBizCore();
    host.Services.AddMcpServer(o => o.ServerInfo = ServerInfo.Implementation).WithStdioServerTransport().WithTools<TrBizTools>().AnswerMistakes();
    await host.Build().RunAsync();
    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(k =>
{
    k.AddServerHeader = false;
    k.Limits.MaxRequestBodySize = 64 * 1024;
});
builder.Services.AddTrBizCore();
builder.Services.AddMcpServer(o => o.ServerInfo = ServerInfo.Implementation)
    .WithHttpTransport(o => o.SessionMode = HttpServerSessionMode.Stateless)
    .WithTools<TrBizTools>()
    .AnswerMistakes();
var proxy = ReverseProxy.Read(builder.Configuration, "TRBIZ_TRUSTED_PROXIES");
proxy.AddTo(builder.Services);
var perMinute = builder.Configuration.GetValue("TRBIZ_RATE_LIMIT_PER_MINUTE", 60);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx => RateLimitPartition.GetFixedWindowLimiter(
        ClientKey(ctx),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute * 2, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    o.AddPolicy("mcp", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ClientKey(ctx),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});

var app = builder.Build();
var apiKey = app.Configuration["TRBIZ_API_KEY"];
var allowedOrigins = (app.Configuration["TRBIZ_ALLOWED_ORIGINS"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
if (string.IsNullOrEmpty(apiKey)) app.Logger.LogWarning("TRBIZ_API_KEY tanımlı değil: /mcp adresine ulaşan herkes araçları kullanabilir. İnternete açmadan önce tanımlayın.");
proxy.UseIn(app, cookies: false);

app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h["X-Content-Type-Options"] = "nosniff";
    h["X-Frame-Options"] = "DENY";
    h["Referrer-Policy"] = "no-referrer";
    h["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";
    h["Cache-Control"] = "no-store";
    await next();
});

app.UseRateLimiter();

app.Use(async (ctx, next) =>
{
    try
    {
        await next();
    }
    catch (BadHttpRequestException ex) when (!ctx.Response.HasStarted)
    {
        // A body that is too large or cut off is the sender's fault; a stack trace for each one would fill the log.
        ctx.Response.StatusCode = ex.StatusCode;
    }
});

app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/mcp") && ctx.Request.Headers.Origin.ToString() is { Length: > 0 } origin && !OriginAllowed(origin))
    {
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    if (!string.IsNullOrEmpty(apiKey) && ctx.Request.Path.StartsWithSegments("/mcp") && !KeyMatches(ctx.Request.Headers["X-Api-Key"].ToString(), apiKey))
    {
        ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }
    await next();
});

app.MapGet("/health", () => Results.Text("ok"));
app.MapMcp("/mcp").RequireRateLimiting("mcp");
app.Run();

// A browser always sends Origin, MCP clients do not. A page the user happens to open must not drive a server on their machine,
// also when DNS rebinding makes the page look like the same host.
bool OriginAllowed(string origin) =>
    allowedOrigins.Contains(origin) || (Uri.TryCreate(origin, UriKind.Absolute, out var u) && u.IsLoopback);

// One IPv6 customer owns a whole /64, so the limit counts the network and not the single address.
static string ClientKey(HttpContext ctx)
{
    var address = ctx.Connection.RemoteIpAddress;
    if (address is null) return "unknown";
    if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
    if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6) return address.ToString();
    var b = address.GetAddressBytes();
    Array.Clear(b, 8, 8);
    return new IPAddress(b) + "/64";
}

static bool KeyMatches(string given, string expected) =>
    CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(given)), SHA256.HashData(Encoding.UTF8.GetBytes(expected)));

public partial class Program;

namespace TrBiz.Mcp
{
    public static class ServerInfo
    {
        public static readonly ModelContextProtocol.Protocol.Implementation Implementation = new() { Name = "trbiz-mcp", Version = "0.5.0", Title = "TrBiz — Türkiye iş verisi" };
    }

    public static class ServiceRegistration
    {
        /// <summary>
        /// An amount or a date that cannot be read is an answer for the caller. The library would log each one as an unhandled
        /// exception, and among thousands of those nobody would see a real failure.
        /// </summary>
        public static IMcpServerBuilder AnswerMistakes(this IMcpServerBuilder server) =>
            server.WithRequestFilters(f => f.AddCallToolFilter(next => async (context, ct) =>
            {
                try
                {
                    return await next(context, ct);
                }
                catch (McpException ex) when (ex is not McpProtocolException)
                {
                    return Refuse(ex.Message);
                }
                catch (ArgumentException ex) when (ex.ParamName == "arguments")
                {
                    var missing = System.Text.RegularExpressions.Regex.Match(ex.Message, @"required parameter '(\w+)'");
                    return Refuse(missing.Success ? $"'{missing.Groups[1].Value}' alanı zorunlu." : "Araca verilen alanlar okunamadı.");
                }
                catch (System.Text.Json.JsonException)
                {
                    return Refuse("Bir alanın türü yanlış: tutar, tarih ve kimlik numarası metin olarak yazılır.");
                }
            }));

        private static CallToolResult Refuse(string text) => new() { IsError = true, Content = [new TextContentBlock { Text = text }] };

        public static IServiceCollection AddTrBizCore(this IServiceCollection services)
        {
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton<ITcmbClient>(sp => new TcmbClient(
                new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(10) }),
                sp.GetRequiredService<TimeProvider>()));
            return services;
        }
    }
}
