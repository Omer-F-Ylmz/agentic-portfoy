using System.Collections.Concurrent;
using System.Diagnostics;
using ModelContextProtocol.Client;

var urls = (args.Length > 0 ? args[0] : "http://127.0.0.1:5077/mcp,http://127.0.0.1:5078/mcp").Split(',');
var rps = args.Length > 1 ? int.Parse(args[1]) : 50;
var seconds = args.Length > 2 ? int.Parse(args[2]) : 30;
var outPath = args.Length > 3 ? args[3] : "load-report.md";

var clients = new List<McpClient>();
foreach (var u in urls)
    clients.Add(await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(u), TransportMode = HttpTransportMode.StreamableHttp })));

(string Tool, Dictionary<string, object?> Args)[] mix =
[
    ("is_business_day", new() { ["date"] = "2026-03-19" }),
    ("calculate_vat", new() { ["amount"] = "12.500", ["rate"] = "20" }),
    ("business_days_between", new() { ["start"] = "2026-01-01", ["end"] = "2026-12-31" }),
    ("get_exchange_rate", new() { ["currency"] = "USD" }),
    ("validate_identifier", new() { ["type"] = "iban", ["value"] = "TR330006100519786457841326" }),
];

foreach (var c in clients) await c.CallToolAsync("get_exchange_rate", mix[3].Args);

var latencies = new ConcurrentBag<double>();
var perServer = new ConcurrentDictionary<int, int>();
var errors = 0;
var total = rps * seconds;
var interval = TimeSpan.FromSeconds(1.0 / rps);
var tasks = new List<Task>(total);
var start = Stopwatch.StartNew();

for (var i = 0; i < total; i++)
{
    var due = interval * i;
    var now = start.Elapsed;
    if (due > now) await Task.Delay(due - now);
    var idx = i;
    tasks.Add(Task.Run(async () =>
    {
        var server = idx % clients.Count;
        var (tool, a) = mix[idx % mix.Length];
        var sw = Stopwatch.StartNew();
        try
        {
            var r = await clients[server].CallToolAsync(tool, a);
            sw.Stop();
            if (r.IsError == true) Interlocked.Increment(ref errors);
            else
            {
                latencies.Add(sw.Elapsed.TotalMilliseconds);
                perServer.AddOrUpdate(server, 1, (_, n) => n + 1);
            }
        }
        catch
        {
            Interlocked.Increment(ref errors);
        }
    }));
}
await Task.WhenAll(tasks);
var elapsed = start.Elapsed.TotalSeconds;

var sorted = latencies.Order().ToArray();
double P(double p) => sorted.Length == 0 ? 0 : sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Length) - 1, 0, sorted.Length - 1)];

var md = $"""
## Yük testi

| Ölçü | Değer |
|---|---|
| Hedef | {rps} RPS × {seconds} sn ({total} çağrı) |
| Gerçekleşen | {total / elapsed:F1} RPS |
| Başarılı | {sorted.Length} |
| Hata | {errors} ({(double)errors / total:P1}) |
| p50 | {P(0.50):F1} ms |
| p95 | {P(0.95):F1} ms |
| p99 | {P(0.99):F1} ms |
| Sunucu dağılımı (stateless) | {string.Join(" / ", perServer.OrderBy(k => k.Key).Select(k => $"#{k.Key + 1}={k.Value}"))} |

Ortam: yerel makine, 2 ayrı TrBiz.Mcp süreci, Mcp-Session-Id yok. Tarih: {DateTimeOffset.Now:yyyy-MM-dd HH:mm}
""";
await File.WriteAllTextAsync(outPath, md);
Console.WriteLine(md);
foreach (var c in clients) await c.DisposeAsync();
return errors == 0 && P(0.95) < 300 ? 0 : 1;
