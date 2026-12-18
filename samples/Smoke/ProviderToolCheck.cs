using System.ComponentModel;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Omer.AgentKit;

static class ProviderToolCheck
{
    public static async Task<int> RunAsync()
    {
        var ok = 0;
        foreach (var p in Providers.DefaultChain())
        {
            if (!p.IsConfigured) continue;
            if (!p.SupportsToolCalls)
            {
                Console.WriteLine($"[tool:{p.Name}] ATLANDI: araç çağrısı yönlendirmede kapalı");
                continue;
            }
            var calls = 0;
            var kdv = AIFunctionFactory.Create(([Description("tutar")] string tutar) => { calls++; return $"kdv={TrNumber.Format(TrNumber.Parse(tutar) * 0.2m)}"; }, "kdv", "Tutarın %20 KDV'sini hesaplar");
            try
            {
                using var kit = AgentKit.Create(new AgentKitOptions { Providers = [p], EnableTelemetry = false });
                var agent = new ChatClientAgent(kit.Chat, instructions: "Hesap için aracı kullan.", tools: [kdv]);
                var r = await agent.RunAsync("1.000 TL'nin KDV'si?");
                var good = calls > 0 && r.Text.Contains("200");
                if (good) ok++;
                Console.WriteLine($"[tool:{p.Name}] {(good ? "OK" : "ZAYIF")} calls={calls}");
            }
            catch (Exception ex)
            {
                var inner = ex is AggregateException ag ? ag.InnerExceptions[0] : ex;
                var raw = (inner.InnerException as System.ClientModel.ClientResultException)?.GetRawResponse()?.Content?.ToString().Replace("\n", " ") ?? "";
                Console.WriteLine($"[tool:{p.Name}] HATA {inner.Message.Split('\n')[0]} {raw[..Math.Min(200, raw.Length)]}");
            }
        }
        return ok;
    }
}
