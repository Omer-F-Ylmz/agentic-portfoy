using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace TrBiz.Tests;

public class StdioTests
{
    [Fact]
    public async Task Stdio_mode_serves_same_tools()
    {
        var dll = typeof(Program).Assembly.Location;
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "trbiz",
            Command = "dotnet",
            Arguments = [dll, "--stdio"],
        });
        await using var client = await McpClient.CreateAsync(transport);
        var tools = await client.ListToolsAsync();
        Assert.Equal(8, tools.Count);
        var r = await client.CallToolAsync("is_business_day", new Dictionary<string, object?> { ["date"] = "2026-10-29" });
        Assert.NotEqual(true, r.IsError);
        Assert.False(r.StructuredContent!.Value.GetProperty("isBusinessDay").GetBoolean());
    }
}
