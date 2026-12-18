using System.ComponentModel;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Omer.AgentKit;

static class ProviderToolCheck
{
    public static async Task<int> RunAsync()
    {
        var exit = 0;
        foreach (var p in Providers.DefaultChain())
        {
            if (!p.IsConfigured) continue;
            if (!p.SupportsToolCalls)
            {
                Console.WriteLine($"[tool:{p.Name}] ATLANDI: araç çağrısı yönlendirmede kapalı (thought_signature)");
                continue;
            }
            var calls = 0;
            var kdv = AIFunctionFactory.Create(([Description("tutar")] string tutar) => { calls++; return $"kdv={TrNumber.Format(TrNumber.Parse(tutar) * 0.2m)}"; }, "kdv", "Tutarın %20 KDV'sini hesaplar");
            try
            {
                using var kit = AgentKit.Create(new AgentKitOptions { Providers = [p], EnableTelemetry = false });
                var agent = new ChatClientAgent(kit.Chat, instructions: "Hesap için aracı kullan.", tools: [kdv]);
                var r = await agent.RunAsync("1.000 TL'nin KDV'si?");
                Console.WriteLine($"[tool:{p.Name}] OK calls={calls} '{r.Text.Trim().Replace('\n', ' ')[..Math.Min(80, r.Text.Trim().Length)]}'");
                if (calls == 0) exit = 1;
            }
            catch (Exception ex)
            {
                exit = 1;
                var inner = ex is AggregateException ag ? ag.InnerExceptions[0] : ex;
                var raw = (inner.InnerException as System.ClientModel.ClientResultException)?.GetRawResponse()?.Content?.ToString() ?? "";
                Console.WriteLine($"[tool:{p.Name}] HATA {inner.Message.Split('\n')[0]} {raw.Replace("\n", " ")[..Math.Min(600, raw.Replace("\n", " ").Length)]}");
            }
        }
        return exit;
    }
}
