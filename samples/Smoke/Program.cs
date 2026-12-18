using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Omer.AgentKit;

var plainOk = 0;
foreach (var provider in Providers.DefaultChain())
{
    if (!provider.IsConfigured)
    {
        Console.WriteLine($"[{provider.Name}] ATLANDI: {provider.ApiKeyEnv} yok");
        continue;
    }
    var sw = Stopwatch.StartNew();
    try
    {
        using var client = provider.CreateClient();
        var r = await client.GetResponseAsync("Sadece 'tamam' yaz.");
        plainOk++;
        Console.WriteLine($"[{provider.Name}] OK {sw.ElapsedMilliseconds} ms model={provider.Model} in={r.Usage?.InputTokenCount} out={r.Usage?.OutputTokenCount}");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[{provider.Name}] HATA {sw.ElapsedMilliseconds} ms model={provider.Model}: {Short(ex)}");
    }
}

var budget = new TokenBudget(20_000);
var router = new LlmRouter(Providers.DefaultChain());
IChatClient chat = new BudgetChatClient(router, budget);
var functionChat = chat.AsBuilder().UseFunctionInvocation().Build();

var agent = new ChatClientAgent(functionChat,
    instructions: "Türkçe yanıt ver. Hesap gerektiğinde mutlaka araç kullan ve sayıları aracın döndürdüğü biçimde aynen yaz.",
    name: "SmokeAgent",
    tools: [AIFunctionFactory.Create(Tools.Kdv)]);

var agentOk = false;
var sw2 = Stopwatch.StartNew();
try
{
    var run = await agent.RunAsync("12.500 TL'lik hizmetin %20 KDV'si ve KDV dahil toplamı nedir?");
    agentOk = Tools.Calls > 0 && run.Text.Contains("2.500") && run.Text.Contains("15.000");
    Console.WriteLine($"[agent] {(agentOk ? "OK" : "HATA")} {sw2.ElapsedMilliseconds} ms saglayici={router.LastProvider} arac_cagrisi={Tools.Calls} token={budget.Used}");
}
catch (Exception ex)
{
    Console.WriteLine($"[agent] HATA: {Short(ex)}");
}

var toolOk = await ProviderToolCheck.RunAsync();
var pass = plainOk > 0 && agentOk && toolOk > 0;
Console.WriteLine($"SONUC: {(pass ? "GECTI" : "KALDI")} duz={plainOk} arac_saglayici={toolOk} ajan={agentOk}");
return pass ? 0 : 1;

static string Short(Exception ex)
{
    var inner = ex is AggregateException ag ? ag.InnerExceptions[0] : ex;
    var line = inner.Message.Split('\n')[0];
    return line[..Math.Min(160, line.Length)];
}

static class Tools
{
    public static int Calls;

    [Description("Tutar ve KDV oranından KDV tutarını ve KDV dahil toplamı hesaplar")]
    public static string Kdv(
        [Description("KDV hariç tutar, kullanıcının yazdığı biçimde metin olarak, ör. \"12.500\" veya \"12.500,75\"")] string tutar,
        [Description("KDV oranı, yüzde olarak, ör. \"20\"")] string oran)
    {
        Interlocked.Increment(ref Calls);
        var t = TrNumber.Parse(tutar);
        var o = TrNumber.Parse(oran);
        var kdv = Math.Round(t * o / 100m, 2);
        return $"tutar={TrNumber.Format(t)} TL kdv={TrNumber.Format(kdv)} TL toplam={TrNumber.Format(t + kdv)} TL";
    }
}
