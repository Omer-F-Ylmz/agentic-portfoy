using System.IO.Pipelines;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using TrBiz.Core;
using TrBiz.Mcp;

namespace Tarayici;

/// <summary>The MCP server itself, on the transport it also uses in a terminal: one JSON-RPC message per line, here through memory.</summary>
[SupportedOSPlatform("browser")]
public static partial class TrBizInBrowser
{
    private static readonly Dictionary<string, TaskCompletionSource<string>> Waiting = [];
    private static StreamWriter? _in;

    [JSExport]
    internal static void Start(string rates)
    {
        var (toServer, fromServer) = (new Pipe(), new Pipe());
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        // TCMB does not answer pages of other sites. The bulletins were copied next to this page when it was published.
        services.AddSingleton<ITcmbClient>(new TcmbClient(new HttpClient { BaseAddress = new Uri(rates) }));
        services.AddMcpServer(o => o.ServerInfo = ServerInfo.Implementation)
            .WithStreamServerTransport(toServer.Reader.AsStream(), fromServer.Writer.AsStream())
            .WithTools<TrBizTools>()
            .AnswerMistakes();
        var server = services.BuildServiceProvider().GetRequiredService<McpServer>();
        _in = new StreamWriter(toServer.Writer.AsStream(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        _ = server.RunAsync();
        _ = ReadAsync(new StreamReader(fromServer.Reader.AsStream(), Encoding.UTF8));
    }

    /// <summary>Hands one message to the server. A request gets its answer; a notification gets an empty text.</summary>
    [JSExport]
    internal static async Task<string> Ask(string message)
    {
        var id = JsonNode.Parse(message)?["id"]?.ToJsonString();
        TaskCompletionSource<string>? answer = null;
        if (id is not null) Waiting[id] = answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await _in!.WriteLineAsync(message.ReplaceLineEndings(" "));
        return answer is null ? "" : await answer.Task;
    }

    private static async Task ReadAsync(StreamReader lines)
    {
        while (await lines.ReadLineAsync() is { } line)
            if (JsonNode.Parse(line)?["id"]?.ToJsonString() is { } id && Waiting.Remove(id, out var answer)) answer.SetResult(line);
    }
}
