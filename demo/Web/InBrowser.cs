using System.Net;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using System.Text.Json;
using Esnaf.Knowledge;
using Esnaf.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Nobetci.Core;
using Nobetci.Web;

namespace Tarayici;

/// <summary>
/// The published web applications without a network. They run in the page, with their own database in memory; the page hands a
/// request in and gets the response back. Nothing a visitor writes leaves the tab.
/// </summary>
[SupportedOSPlatform("browser")]
public static partial class InBrowser
{
    private const string Home = "/uygulama";

    /// <summary>Known to every visitor: the site and its people are invented, and each tab has a site of its own.</summary>
    private const string Password = "deneme-sitesi";
    private const string FlatCode = "CNAR-2026";
    private static readonly Uri Origin = new("https://demo.test/");
    private static HttpMessageInvoker? _client;
    private static Watch? _watch;
    private static readonly CookieContainer Cookies = new();
    private static readonly List<ToolRun> Seen = [];

    private sealed record ToolRun(string Arac, object Girdi, object? Cikti);

    /// <summary>The embedding model weighs more than a hundred megabytes. Without it the search works by words alone.</summary>
    private sealed class NoEmbedder : IEmbedder
    {
        public int Dimensions => 1;

        public float[] Embed(string text) => [0];
    }

    [JSExport]
    internal static async Task Start(string name)
    {
        Directory.CreateDirectory(Home + "/belge");
        var app = name switch
        {
            "nobetci" => NobetciApp.Create(Options("Nobetci.Web", "--NOBETCI_DEMO=1", "--NOBETCI_LLM=offline", "--NOBETCI_JOBS=off", $"--NOBETCI_DB={Home}/n.db", $"--NOBETCI_DEMO_CODE={FlatCode}",
                $"--NOBETCI_USERS=yonetici:manager:{SecretHash.Create(Password)};denetci:auditor:{SecretHash.Create(Password)}"), Prepare),
            "esnaf" => EsnafApp.Create(Options("Esnaf.Web", "--ESNAF_LLM=offline", "--ESNAF_CHAT_PER_MINUTE=1000", "--ESNAF_ADMIN_USER=yonetici", $"--ESNAF_ADMIN_HASH={PasswordHash.Create(Password)}", $"--ESNAF_DB={Home}/e.db", $"--ESNAF_KNOWLEDGE_DB={Home}/k.db", $"--ESNAF_SEED_DOCS={Home}/belge"), b =>
            {
                b.Services.AddSingleton<IEmbedder, NoEmbedder>();
                b.Services.AddSingleton(Esnaf.Agent.RuleChatClient.WithTools(TimeProvider.System, (tool, input, output) => Seen.Add(new ToolRun(tool, input, output))));
                Prepare(b);
            }),
            _ => throw new ArgumentException("Bilinmeyen uygulama: " + name),
        };
        if (name == "nobetci")
        {
            await NobetciApp.PrepareAsync(app);
            _watch = app.Services.GetRequiredService<Watch>();
            await Work();
            await _watch.RoundAsync();
        }
        else
        {
            foreach (var file in typeof(InBrowser).Assembly.GetManifestResourceNames().Where(n => n.StartsWith("belge/", StringComparison.Ordinal)))
            {
                await using var source = typeof(InBrowser).Assembly.GetManifestResourceStream(file)!;
                await using var target = File.Create($"{Home}/{file}");
                await source.CopyToAsync(target);
            }
            await EsnafApp.PrepareAsync(app);
            await SalonBook.FillAsync(app.Services);
        }
        await app.StartAsync();
        _client = new HttpMessageInvoker(app.GetTestServer().CreateHandler());
    }

    private static WebApplicationOptions Options(string assembly, params string[] settings) =>
        new() { ApplicationName = assembly, ContentRootPath = Home, WebRootPath = Home, Args = [.. settings, "--hostBuilder:reloadConfigOnChange=false"] };

    private static void Prepare(WebApplicationBuilder builder)
    {
        builder.WebHost.UseTestServer();
        // The limits protect a server from a crowd. Here every visitor has a server of their own, and a quick one would only lock themselves out.
        builder.Services.PostConfigure<Microsoft.AspNetCore.RateLimiting.RateLimiterOptions>(o => o.GlobalLimiter = null);
        builder.Services.AddSingleton<IHostLifetime, TabLifetime>();
        builder.Services.AddSingleton<IDataProtectionProvider>(new TabProtection());
        builder.Logging.ClearProviders().AddProvider(new TabLogger());
    }

    /// <summary>What the watch does every minute on a server: sort new messages, open orders, look at deadlines. Here the page says when.</summary>
    [JSExport]
    internal static async Task Work()
    {
        for (var i = 0; i < 10 && await _watch!.StepAsync(); i++) await Task.Yield();
    }

    [JSExport]
    internal static async Task<string> Send(string method, string path, string contentType, byte[] body)
    {
        var url = new Uri(Origin, path);
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (body.Length > 0 || method == "POST")
        {
            request.Content = new ByteArrayContent(body);
            if (contentType.Length > 0) request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
        }
        if (Cookies.GetCookieHeader(url) is { Length: > 0 } sent) request.Headers.TryAddWithoutValidation("Cookie", sent);
        using var response = await _client!.SendAsync(request, CancellationToken.None);
        if (response.Headers.TryGetValues("Set-Cookie", out var given))
            foreach (var c in given) Cookies.SetCookies(url, c);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        return JsonSerializer.Serialize(new Answer((int)response.StatusCode, response.Headers.Location is { } l ? new Uri(url, l).PathAndQuery : null,
            response.Content.Headers.ContentType?.ToString() ?? "", response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName, System.Text.Encoding.UTF8.GetString(bytes)));
    }

    /// <summary>The tools that have run since the last question, so that a page can show what happened behind an answer.</summary>
    [JSExport]
    internal static string Tools()
    {
        var text = JsonSerializer.Serialize(Seen, Web);
        Seen.Clear();
        return text;
    }

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web) { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private sealed record Answer(int Status, string? Location, string Type, string? FileName, string Text);
}
