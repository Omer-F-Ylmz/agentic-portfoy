using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using TrBiz.Core;

namespace TrBiz.Tests;

public sealed class TrBizFactory : WebApplicationFactory<Program>
{
    public string? ApiKey { get; init; }
    public int RateLimit { get; init; } = 1000;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("TRBIZ_RATE_LIMIT_PER_MINUTE", RateLimit.ToString());
        if (ApiKey is not null) builder.UseSetting("TRBIZ_API_KEY", ApiKey);
        builder.ConfigureServices(s =>
        {
            s.RemoveAll<ITcmbClient>();
            s.AddSingleton<ITcmbClient>(new FakeTcmb());
        });
    }

    public async Task<McpClient> ConnectAsync(string? apiKey = null)
    {
        var http = CreateClient();
        if (apiKey is not null) http.DefaultRequestHeaders.Add("X-Api-Key", apiKey);
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, "/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
        }, http);
        return await McpClient.CreateAsync(transport);
    }

    private sealed class FakeTcmb : ITcmbClient
    {
        public Task<TcmbBulletin> GetBulletinAsync(DateOnly? date = null, CancellationToken ct = default) =>
            Task.FromResult(TcmbParser.Parse(TcmbTests.Xml(date is { } d ? d.ToString("dd.MM.yyyy") : "18.12.2026")));
    }
}

public class McpServerTests : IClassFixture<TrBizFactory>
{
    private static readonly string[] ExpectedTools =
    [
        "business_days_between", "calculate_vat", "calculate_withholding", "convert_currency",
        "get_exchange_rate", "is_business_day", "list_holidays", "validate_identifier"
    ];

    private readonly TrBizFactory _factory;

    public McpServerTests(TrBizFactory factory) => _factory = factory;

    private static JsonElement Structured(CallToolResult r)
    {
        Assert.NotEqual(true, r.IsError);
        Assert.NotNull(r.StructuredContent);
        return r.StructuredContent!.Value;
    }

    private static string ErrorText(CallToolResult r)
    {
        Assert.True(r.IsError);
        return string.Concat(r.Content.OfType<TextContentBlock>().Select(t => t.Text));
    }

    [Fact]
    public async Task Lists_exactly_eight_readonly_tools_with_schemas()
    {
        await using var client = await _factory.ConnectAsync();
        var tools = await client.ListToolsAsync();
        Assert.Equal(ExpectedTools, tools.Select(t => t.Name).Order());
        foreach (var t in tools)
        {
            Assert.False(string.IsNullOrWhiteSpace(t.Description));
            Assert.True(t.ProtocolTool.Annotations?.ReadOnlyHint);
            Assert.NotNull(t.ProtocolTool.OutputSchema);
            Assert.True(t.Description.Length < 400);
        }
    }

    [Fact]
    public async Task Tool_descriptions_match_snapshot()
    {
        await using var client = await _factory.ConnectAsync();
        var tools = await client.ListToolsAsync();
        var snapshot = string.Join("\n", tools.OrderBy(t => t.Name).Select(t => $"{t.Name}: {t.Description}"));
        var path = Path.Combine(AppContext.BaseDirectory, "tool-snapshot.txt");
        var expected = File.ReadAllText(path).ReplaceLineEndings("\n").Trim();
        Assert.Equal(expected, snapshot.Trim());
    }

    [Fact]
    public async Task Wrong_arguments_are_explained()
    {
        await using var client = await _factory.ConnectAsync();
        Assert.Equal("'amount' alanı zorunlu.", ErrorText(await client.CallToolAsync("convert_currency", new Dictionary<string, object?> { ["from"] = "USD", ["to"] = "TRY" })));
        Assert.StartsWith("Bir alanın türü yanlış", ErrorText(await client.CallToolAsync("is_business_day", new Dictionary<string, object?> { ["date"] = new Dictionary<string, object?> { ["x"] = 1 } })), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Exchange_rate_and_conversion()
    {
        await using var client = await _factory.ConnectAsync();
        var rate = Structured(await client.CallToolAsync("get_exchange_rate", new Dictionary<string, object?> { ["currency"] = "usd" }));
        Assert.Equal(51.2318m, rate.GetProperty("forexBuying").GetDecimal());
        Assert.Equal("2026-12-18", rate.GetProperty("bulletinDate").GetString());

        var conv = Structured(await client.CallToolAsync("convert_currency", new Dictionary<string, object?> { ["amount"] = "1.000", ["from"] = "USD", ["to"] = "TRY" }));
        Assert.Equal(51231.8m, conv.GetProperty("result").GetDecimal());
        Assert.Equal("forex_buying", conv.GetProperty("rateKind").GetString());
    }

    [Fact]
    public async Task Calendar_tools()
    {
        await using var client = await _factory.ConnectAsync();
        var day = Structured(await client.CallToolAsync("is_business_day", new Dictionary<string, object?> { ["date"] = "19.03.2026" }));
        Assert.True(day.GetProperty("isBusinessDay").GetBoolean());
        Assert.Equal("half_day", day.GetProperty("status").GetString());

        var between = Structured(await client.CallToolAsync("business_days_between", new Dictionary<string, object?> { ["start"] = "2026-01-01", ["end"] = "2026-01-31" }));
        Assert.Equal(21, between.GetProperty("businessDays").GetInt32());

        var hol = Structured(await client.CallToolAsync("list_holidays", new Dictionary<string, object?> { ["year"] = 2027 }));
        Assert.Contains(hol.GetProperty("holidays").EnumerateArray(), h => h.GetProperty("date").GetString() == "2027-03-09");
    }

    [Fact]
    public async Task Tax_tools()
    {
        await using var client = await _factory.ConnectAsync();
        var vat = Structured(await client.CallToolAsync("calculate_vat", new Dictionary<string, object?> { ["amount"] = "12.500", ["rate"] = "20" }));
        Assert.Equal(2500m, vat.GetProperty("vat").GetDecimal());
        Assert.Equal(15000m, vat.GetProperty("gross").GetDecimal());

        var w = Structured(await client.CallToolAsync("calculate_withholding", new Dictionary<string, object?> { ["amount"] = "10.000", ["vatRate"] = "20", ["jobType"] = "danismanlik" }));
        Assert.Equal("ok", w.GetProperty("status").GetString());
        Assert.Equal(1800m, w.GetProperty("withheldVat").GetDecimal());

        var ask = Structured(await client.CallToolAsync("calculate_withholding", new Dictionary<string, object?> { ["amount"] = "10.000", ["vatRate"] = "20" }));
        Assert.Equal("needs_input", ask.GetProperty("status").GetString());
        Assert.True(ask.GetProperty("options").GetArrayLength() >= 10);
    }

    [Fact]
    public async Task Identifier_tool_masks_values()
    {
        await using var client = await _factory.ConnectAsync();
        var r = await client.CallToolAsync("validate_identifier", new Dictionary<string, object?> { ["type"] = "tckn", ["value"] = "10000000146" });
        var s = Structured(r);
        Assert.True(s.GetProperty("isValid").GetBoolean());
        var all = string.Concat(r.Content.OfType<TextContentBlock>().Select(t => t.Text)) + s.GetRawText();
        Assert.DoesNotContain("10000000146", all);
    }

    [Theory]
    [InlineData("calculate_vat", "amount", "abc", "Sayı okunamadı")]
    [InlineData("is_business_day", "date", "dün", "Tarih okunamadı")]
    [InlineData("get_exchange_rate", "currency", "XYZ", "bülteninde yok")]
    [InlineData("validate_identifier", "type", "pasaport", "vkn, tckn veya iban")]
    public async Task User_errors_are_returned_as_tool_errors(string tool, string arg, string value, string expected)
    {
        await using var client = await _factory.ConnectAsync();
        var args = tool switch
        {
            "calculate_vat" => new Dictionary<string, object?> { [arg] = value, ["rate"] = "20" },
            "validate_identifier" => new Dictionary<string, object?> { [arg] = value, ["value"] = "1" },
            _ => new Dictionary<string, object?> { [arg] = value },
        };
        Assert.Contains(expected, ErrorText(await client.CallToolAsync(tool, args)));
    }

    [Fact]
    public async Task Unsupported_year_is_explained()
    {
        await using var client = await _factory.ConnectAsync();
        Assert.Contains("2025-2027", ErrorText(await client.CallToolAsync("list_holidays", new Dictionary<string, object?> { ["year"] = 2028 })));
    }

    [Fact]
    public async Task Oversized_input_is_rejected()
    {
        await using var client = await _factory.ConnectAsync();
        var r = await client.CallToolAsync("calculate_vat", new Dictionary<string, object?> { ["amount"] = new string('1', 200), ["rate"] = "20" });
        Assert.Contains("64 karakter", ErrorText(r));
    }

    [Fact]
    public async Task Stateless_no_session_header()
    {
        var http = _factory.CreateClient();
        using var req = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""", System.Text.Encoding.UTF8, "application/json")
        };
        req.Headers.Accept.ParseAdd("application/json");
        req.Headers.Accept.ParseAdd("text/event-stream");
        using var res = await http.SendAsync(req);
        Assert.False(res.Headers.Contains("Mcp-Session-Id"));
        Assert.Equal("nosniff", res.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact]
    public async Task Health_endpoint()
    {
        var res = await _factory.CreateClient().GetStringAsync("/health");
        Assert.Equal("ok", res);
    }
}

public class McpSecurityTests
{
    private static readonly string TestKey = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));

    [Fact]
    public async Task Api_key_is_enforced_when_configured()
    {
        await using var factory = new TrBizFactory { ApiKey = TestKey };
        var res = await factory.CreateClient().PostAsync("/mcp", new StringContent("{}"));
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);

        await using var client = await factory.ConnectAsync(TestKey);
        Assert.Equal(8, (await client.ListToolsAsync()).Count);

        var health = await factory.CreateClient().GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    [Fact]
    public async Task Wrong_api_key_is_rejected()
    {
        await using var factory = new TrBizFactory { ApiKey = TestKey };
        var http = factory.CreateClient();
        http.DefaultRequestHeaders.Add("X-Api-Key", "yanlis");
        var res = await http.PostAsync("/mcp", new StringContent("{}"));
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Rate_limit_applies_to_valid_mcp_calls()
    {
        await using var factory = new TrBizFactory { RateLimit = 3 };
        await using var client = await factory.ConnectAsync();
        var errors = 0;
        for (var i = 0; i < 6; i++)
        {
            try { await client.ListToolsAsync(); }
            catch (Exception) { errors++; }
        }
        Assert.True(errors > 0);
    }

    [Fact]
    public async Task Rate_limit_applies_to_malformed_requests_too()
    {
        await using var factory = new TrBizFactory { RateLimit = 3 };
        var http = factory.CreateClient();
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 10; i++)
            codes.Add((await http.PostAsync("/mcp", new StringContent("{}"))).StatusCode);
        Assert.Contains(HttpStatusCode.TooManyRequests, codes);
    }

    [Fact]
    public async Task Spoofed_forwarded_for_does_not_bypass_rate_limit()
    {
        await using var factory = new TrBizFactory { RateLimit = 3 };
        var http = factory.CreateClient();
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 10; i++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent("{}") };
            req.Headers.Add("X-Forwarded-For", $"10.0.0.{i}");
            codes.Add((await http.SendAsync(req)).StatusCode);
        }
        Assert.Contains(HttpStatusCode.TooManyRequests, codes);
    }

    [Fact]
    public async Task Guessing_the_api_key_hits_the_rate_limit()
    {
        await using var factory = new TrBizFactory { ApiKey = TestKey, RateLimit = 3 };
        var http = factory.CreateClient();
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 10; i++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent("{}") };
            req.Headers.Add("X-Api-Key", "tahmin-" + i);
            codes.Add((await http.SendAsync(req)).StatusCode);
        }
        Assert.Contains(HttpStatusCode.Unauthorized, codes);
        Assert.Equal(HttpStatusCode.TooManyRequests, codes[^1]);
    }

    [Theory]
    [InlineData("https://evil.example", true)]
    [InlineData("http://rebind.evil.example:8080", true)]
    [InlineData("null", true)]
    [InlineData("http://localhost:6274", false)]
    [InlineData("http://127.0.0.1:3000", false)]
    public async Task Pages_from_other_sites_cannot_drive_the_server(string origin, bool refused)
    {
        await using var factory = new TrBizFactory();
        using var req = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json") };
        req.Headers.TryAddWithoutValidation("Origin", origin);
        var res = await factory.CreateClient().SendAsync(req);
        Assert.Equal(refused, res.StatusCode == HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Unknown_host_header_is_rejected()
    {
        await using var factory = new TrBizFactory();
        var http = factory.CreateClient();
        using var req = new HttpRequestMessage(HttpMethod.Get, "/health");
        req.Headers.Host = "evil.example";
        var res = await http.SendAsync(req);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Oversized_body_is_rejected()
    {
        await using var factory = new TrBizFactory();
        var res = await factory.CreateClient().PostAsync("/mcp", new StringContent(new string('x', 200_000), System.Text.Encoding.UTF8, "application/json"));
        Assert.True((int)res.StatusCode >= 400);
    }
}
