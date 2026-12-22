using System.Globalization;
using System.Text;
using System.Text.Json;
using Avci.Agent;
using Avci.Cli;
using Avci.Fetch;
using Avci.Render;
using Microsoft.Extensions.AI;
using Omer.AgentKit;

Console.OutputEncoding = Encoding.UTF8;
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
return await AvciCommand.MainAsync(args, Console.Out, Console.Error);

namespace Avci.Cli
{
    public static class AvciCommand
    {
        public const string Usage = """
            avci audit --input <isletmeler.jsonl> --out <klasör> [seçenekler]

              --sender <dosya.json>   gönderen bilgisi (ad, rol, e-posta, telefon, portföy, paketler); yoksa taslak yazılmaz
              --suppress <dosya>      ret listesi (satır başına alan adı ya da e-posta; # yorum)
              --channel email|whatsapp|both   taslak kanalı (varsayılan both)
              --offline               model çağrılmaz, taslaklar şablondan
              --no-render             Chromium kullanılmaz (betiğe duyarlı "yok"lar "bilinmiyor" olur)
              --concurrency <n>       aynı anda denetlenen işletme (varsayılan 4; alan başına bekleme ayrıca uygulanır)
              --inner-pages <n>       işletme başına en çok iç sayfa (varsayılan 3)

            Girdi satırı: {"id": "...", "name": "...", "sector": "...", "district": "...", "website": "https://..."}
            Çıktı: results.jsonl (yeniden başlatılabilir, biten atlanır) ve kuyruk.md (insan onay kuyruğu). Hiçbir şey gönderilmez.
            """;

        public static async Task<int> MainAsync(string[] args, TextWriter output, TextWriter error, Func<BatchOptions, BatchOptions>? adjust = null, IChatClient? chatOverride = null, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(args);
            if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
            {
                output.WriteLine(Usage);
                return args.Length == 0 ? 2 : 0;
            }
            if (args[0] == "--version")
            {
                output.WriteLine("avci " + typeof(AvciCommand).Assembly.GetName().Version!.ToString(3));
                return 0;
            }
            if (args[0] != "audit")
            {
                error.WriteLine("Bilinmeyen komut: " + args[0]);
                error.WriteLine(Usage);
                return 2;
            }

            var opts = new Dictionary<string, string?>(StringComparer.Ordinal);
            for (var i = 1; i < args.Length; i++)
            {
                var a = args[i];
                if (a is "--offline" or "--no-render") opts[a] = "1";
                else if (a.StartsWith("--", StringComparison.Ordinal) && i + 1 < args.Length) opts[a] = args[++i];
                else
                {
                    error.WriteLine("Anlaşılmayan argüman: " + a);
                    return 2;
                }
            }
            if (!opts.TryGetValue("--input", out var input) || input is null || !File.Exists(input))
            {
                error.WriteLine("--input bulunamadı.");
                return 2;
            }
            if (!opts.TryGetValue("--out", out var outDir) || string.IsNullOrWhiteSpace(outDir))
            {
                error.WriteLine("--out gerekli.");
                return 2;
            }

            SenderProfile? sender = null;
            if (opts.TryGetValue("--sender", out var senderPath) && senderPath is not null)
            {
                try
                {
                    sender = JsonSerializer.Deserialize<SenderProfile>(File.ReadAllText(senderPath), new JsonSerializerOptions(JsonSerializerDefaults.Web));
                }
                catch (Exception ex) when (ex is JsonException or IOException)
                {
                    error.WriteLine("Gönderen dosyası okunamadı: " + ex.Message);
                    return 2;
                }
                if (sender is null || new[] { sender.Name, sender.Email, sender.Phone, sender.PortfolioUrl, sender.PriceListUrl }.Any(string.IsNullOrWhiteSpace))
                {
                    error.WriteLine("Gönderen dosyasında ad, e-posta, telefon, portfolioUrl ve priceListUrl zorunlu.");
                    return 2;
                }
            }
            else output.WriteLine("Not: --sender verilmedi, yalnız denetim yapılacak, taslak yazılmayacak.");

            var channel = opts.GetValueOrDefault("--channel") ?? "both";
            Channel[]? channels = channel switch
            {
                "email" => [Channel.Email],
                "whatsapp" => [Channel.WhatsApp],
                "both" => [Channel.Email, Channel.WhatsApp],
                _ => null,
            };
            if (channels is null)
            {
                error.WriteLine("--channel email, whatsapp ya da both olmalı.");
                return 2;
            }
            if (!TryInt(opts, "--concurrency", 4, 1, 16, out var concurrency) || !TryInt(opts, "--inner-pages", 3, 0, 10, out var inner))
            {
                error.WriteLine("--concurrency 1–16, --inner-pages 0–10 arasında olmalı.");
                return 2;
            }

            var options = new BatchOptions
            {
                InputPath = input,
                OutputDir = outDir,
                Sender = sender,
                SuppressionPath = opts.GetValueOrDefault("--suppress"),
                Channels = channels,
                Concurrency = concurrency,
                MaxInnerPages = inner,
            };
            options = adjust?.Invoke(options) ?? options;

            using var fetcher = new PoliteFetcher(options.Fetch);
            PlaywrightRenderer? renderer = null;
            if (!opts.ContainsKey("--no-render"))
            {
                var (r, why) = await PlaywrightRenderer.TryCreateAsync(fetcher, userAgent: options.Fetch.UserAgent).ConfigureAwait(false);
                renderer = r;
                if (r is null) output.WriteLine("Not: Chromium başlatılamadı (" + why + "); betiğe duyarlı \"yok\"lar \"bilinmiyor\" olacak.");
            }
            IChatClient? chat = chatOverride;
            if (chat is null && !opts.ContainsKey("--offline") && sender is not null)
            {
                var providers = Providers.DefaultChain().Where(p => p.IsConfigured).ToList();
                if (providers.Count > 0) chat = new LlmRouter(providers);
                else output.WriteLine("Not: model anahtarı yok, taslaklar şablondan yazılacak.");
            }

            try
            {
                var summary = await new BatchRunner(options, fetcher, renderer, chat, output).RunAsync(ct).ConfigureAwait(false);
                var unknownRate = summary.ScoredCells == 0 ? 0 : (double)summary.UnknownCells / summary.ScoredCells;
                output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Bitti: {summary.Read} işletme, {summary.Audited} denetlendi, {summary.Skipped} önceden bitmiş, {summary.Failed} getirilemedi, {summary.Suppressed} ret listesinde, {summary.InvalidLines} geçersiz satır; {summary.Claims} kanıtlı eksik, bilinmiyor oranı {unknownRate:P1}, {summary.Drafts} taslak."));
                output.WriteLine("Çıktı: " + Path.GetFullPath(outDir));
                return 0;
            }
            finally
            {
                if (renderer is not null) await renderer.DisposeAsync().ConfigureAwait(false);
                (chat as IDisposable)?.Dispose();
            }
        }

        private static bool TryInt(Dictionary<string, string?> opts, string key, int fallback, int min, int max, out int value)
        {
            value = fallback;
            if (!opts.TryGetValue(key, out var s) || s is null) return true;
            return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= min && value <= max;
        }
    }
}
