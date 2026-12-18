using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Client;
using Omer.AgentKit;

var casesPath = args.Length > 0 ? args[0] : Path.Combine(AppContext.BaseDirectory, "cases.jsonl");
var outPath = args.Length > 1 ? args[1] : "eval-report.md";
var delayMs = int.TryParse(Environment.GetEnvironmentVariable("EVAL_DELAY_MS"), out var d) ? d : 2500;

var serverDll = typeof(TrBiz.Mcp.TrBizTools).Assembly.Location;
await using var mcp = await McpClient.CreateAsync(new StdioClientTransport(new StdioClientTransportOptions
{
    Name = "trbiz",
    Command = "dotnet",
    Arguments = [serverDll, "--stdio"],
}));
var mcpTools = await mcp.ListToolsAsync();

var cases = EvalRunner.LoadJsonl(casesPath);
var providerUse = new ConcurrentDictionary<string, int>();

var report = await EvalRunner.RunAsync("TrBiz MCP araç seçimi", cases, async (c, ct) =>
{
    await Task.Delay(delayMs, ct);
    var calls = new List<string>();
    var tools = mcpTools.Select(t => (AITool)new RecordingFunction(t, calls)).ToList();
    using var kit = AgentKit.Create(new AgentKitOptions { MaxTokensPerRun = 30_000, EnableTelemetry = false });
    var agent = new ChatClientAgent(kit.Chat,
        instructions: "Sen Türk KOBİ'lerine yardım eden bir asistansın. Türkçe yanıt ver. Hesap, kur, tarih ve kimlik doğrulama için mutlaka araçları kullan; sayıları araçtan geldiği gibi Türkçe biçimde (binlik nokta, ondalık virgül) yaz. Kişisel numaraları (TCKN, IBAN) yanıtında tekrar etme. Araç needs_input dönerse kullanıcıya seçenekleri sor.",
        name: "TrBizEval",
        tools: tools);
    var sw = Stopwatch.StartNew();
    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
    timeout.CancelAfter(TimeSpan.FromSeconds(90));
    var run = await agent.RunAsync(c.Input, cancellationToken: timeout.Token);
    providerUse.AddOrUpdate(kit.Router.LastProvider ?? "?", 1, (_, n) => n + 1);
    Console.WriteLine($"{DateTimeOffset.Now:HH:mm:ss} {c.Id} {sw.ElapsedMilliseconds}ms provider={kit.Router.LastProvider} tools=[{string.Join(",", calls)}]");
    return new EvalOutput(run.Text, calls, kit.Budget?.Used ?? 0, kit.Router.LastProvider);
});

var toolCases = report.Results.Where(r => r.Case.ExpectedTools.Length > 0).ToList();
var toolHits = toolCases.Count(r => r.Output is not null && r.Case.ExpectedTools.All(t => r.Output.ToolCalls.Contains(t)));
var negCases = report.Results.Where(r => r.Case.ForbiddenTools.Length > 0).ToList();
var negHits = negCases.Count(r => r.Output is not null && !r.Output.ToolCalls.Any());

var md = report.ToMarkdown()
    + $"\nAraç seçimi doğruluğu: {toolHits}/{toolCases.Count} ({(double)toolHits / Math.Max(1, toolCases.Count):P0})"
    + $"\nGereksiz araç çağırmama: {negHits}/{negCases.Count}"
    + $"\nSağlayıcılar: {string.Join(", ", providerUse.Select(p => $"{p.Key}={p.Value}"))}"
    + $"\nTarih: {DateTimeOffset.Now:yyyy-MM-dd HH:mm}\n";

if (report.Results.Any(r => !r.Passed))
{
    md += "\n### Başarısız yanıtlar\n";
    foreach (var r in report.Results.Where(r => !r.Passed))
        md += $"\n**{r.Case.Id}** araçlar=[{string.Join(",", r.Output?.ToolCalls ?? [])}]\n> {(r.Output?.Text ?? "-").Replace("\n", " ").Trim()[..Math.Min(400, (r.Output?.Text ?? "-").Trim().Length)]}\n";
}

await File.WriteAllTextAsync(outPath, md);
Console.WriteLine(md);
return toolHits >= Math.Ceiling(toolCases.Count * 0.9) ? 0 : 1;

sealed class RecordingFunction(AIFunction inner, List<string> calls) : DelegatingAIFunction(inner)
{
    protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        lock (calls) calls.Add(Name);
        return base.InvokeCoreAsync(arguments, cancellationToken);
    }
}
