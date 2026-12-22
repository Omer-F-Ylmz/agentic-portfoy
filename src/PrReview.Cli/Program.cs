using System.Globalization;
using PrReview.Agent;
using PrReview.Cli;
using PrReview.Core;
using PrReview.TestGen;
using Omer.AgentKit;

Console.OutputEncoding = System.Text.Encoding.UTF8;
return await Cli.RunAsync(args, Console.Out, Console.Error, Console.In, !Console.IsInputRedirected);

namespace PrReview.Cli
{
    public sealed record CliOptions
    {
        public string? Pr { get; init; }
        public string? Patch { get; init; }
        public string? Base { get; init; }
        public string? Head { get; init; }
        public string Repo { get; init; } = Directory.GetCurrentDirectory();
        public string Format { get; init; } = "md";
        public string? Out { get; init; }
        public int MaxComments { get; init; } = 15;
        public bool Tests { get; init; }
        public bool Post { get; init; }
        public bool Offline { get; init; }
        public AnalyzerMode Analyzers { get; init; } = AnalyzerMode.Build;
        public string? Scope { get; init; }
        public bool TrustBuild { get; init; }
    }

    public static class Cli
    {
        public const string Usage = """
            prr review <owner/repo#N | --patch FILE | --base REF --head REF> [seçenekler]

              --repo DIR            Yerel depo (varsayılan: geçerli klasör)
              --format md|json|sarif  Çıktı biçimi (varsayılan md)
              --out FILE            Çıktıyı dosyaya yaz
              --max-comments N      En fazla yorum (varsayılan 15)
              --analyzers build|inproc|none  Analizör katmanı (varsayılan build; build PR kodunu derler)
              --scope DIR           Kod bağlamını bu klasörle sınırla
              --tests               Doğrulanmış test önerileri üret (PR kodunu ÇALIŞTIRIR; yalnız tek kullanımlık ortamda)
              --trust-build         PR derleme dosyalarını değiştirse de derle (yalnız güvendiğiniz PR'larda)
              --offline             LLM kullanma, yalnız analizörler
              --post                Bulguları PR'a inceleme yorumu olarak gönder (önce özet ve onay)

            prr --version
            """;

        public const string NoKey = "Dil modeli anahtarı bulunamadı; yalnız derleyici ve hazır kurallar çalıştı. Mantık hataları için GROQ_API_KEY gibi bir anahtar tanımlayın.";

        public static (CliOptions? Options, string? Error) Parse(string[] args)
        {
            ArgumentNullException.ThrowIfNull(args);
            if (args.Length == 0 || args[0] != "review") return (null, Usage);
            var o = new CliOptions();
            for (var i = 1; i < args.Length; i++)
            {
                string Next() => i + 1 < args.Length ? args[++i] : throw new FormatException($"{args[i]} bir değer bekliyor");
                try
                {
                    switch (args[i])
                    {
                        case "--patch": o = o with { Patch = Next() }; break;
                        case "--base": o = o with { Base = Next() }; break;
                        case "--head": o = o with { Head = Next() }; break;
                        case "--repo": o = o with { Repo = Next() }; break;
                        case "--format": o = o with { Format = Next() }; break;
                        case "--out": o = o with { Out = Next() }; break;
                        case "--scope": o = o with { Scope = Next() }; break;
                        case "--max-comments":
                            if (!int.TryParse(Next(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n is < 1 or > 100)
                                return (null, "--max-comments 1-100 arası olmalı");
                            o = o with { MaxComments = n };
                            break;
                        case "--analyzers":
                            o = o with
                            {
                                Analyzers = Next() switch
                                {
                                    "build" => AnalyzerMode.Build,
                                    "inproc" => AnalyzerMode.InProcess,
                                    "none" => AnalyzerMode.None,
                                    var x => throw new FormatException($"bilinmeyen analizör modu: {x}"),
                                },
                            };
                            break;
                        case "--tests": o = o with { Tests = true }; break;
                        case "--post": o = o with { Post = true }; break;
                        case "--offline": o = o with { Offline = true }; break;
                        case "--trust-build": o = o with { TrustBuild = true }; break;
                        case "-h" or "--help": return (null, Usage);
                        default:
                            if (args[i].StartsWith('-')) return (null, $"bilinmeyen seçenek: {args[i]}\n\n{Usage}");
                            if (o.Pr is not null) return (null, "birden fazla PR verildi");
                            o = o with { Pr = args[i] };
                            break;
                    }
                }
                catch (FormatException ex)
                {
                    return (null, ex.Message);
                }
            }
            var sources = (o.Pr is null ? 0 : 1) + (o.Patch is null ? 0 : 1) + (o.Base is null && o.Head is null ? 0 : 1);
            if (sources != 1) return (null, "Tam olarak bir kaynak verin: owner/repo#N, --patch ya da --base/--head.\n\n" + Usage);
            if ((o.Base is null) != (o.Head is null)) return (null, "--base ve --head birlikte verilmeli");
            if (o.Pr is not null && Sources.ParsePr(o.Pr) is null) return (null, $"PR biçimi owner/repo#N olmalı: {o.Pr}");
            if (o.Post && o.Pr is null) return (null, "--post yalnız owner/repo#N ile kullanılabilir");
            if (o.Format is not ("md" or "json" or "sarif")) return (null, "--format md, json ya da sarif olmalı");
            return (o, null);
        }

        /// <param name="chain">The model providers to use; the usual ones when nothing is given.</param>
        public static async Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr, TextReader stdin, bool interactive, IReadOnlyList<LlmProvider>? chain = null)
        {
            ArgumentNullException.ThrowIfNull(args);
            ArgumentNullException.ThrowIfNull(stdout);
            ArgumentNullException.ThrowIfNull(stderr);
            ArgumentNullException.ThrowIfNull(stdin);
            if (args is ["--version"])
            {
                await stdout.WriteLineAsync("prr " + typeof(Cli).Assembly.GetName().Version!.ToString(3)).ConfigureAwait(false);
                return 0;
            }
            var (o, error) = Parse(args);
            if (o is null)
            {
                await stderr.WriteLineAsync(error).ConfigureAwait(false);
                return 2;
            }
            var repo = Path.GetFullPath(o.Repo);
            if (!Directory.Exists(repo))
            {
                await stderr.WriteLineAsync(Output.ForConsole("prr: depo klasörü bulunamadı: " + Output.Printable(repo))).ConfigureAwait(false);
                return 2;
            }
            string? worktree = null;
            try
            {
                string root, patch;
                string? title = null, body = null, headSha = null;
                var pr = o.Pr is null ? null : Sources.ParsePr(o.Pr);
                if (o.Patch is not null)
                {
                    root = repo;
                    patch = await File.ReadAllTextAsync(o.Patch).ConfigureAwait(false);
                }
                else if (pr is not null)
                {
                    (worktree, patch, headSha, title, body) = await Sources.FromPullRequestAsync(repo, pr).ConfigureAwait(false);
                    root = worktree;
                }
                else
                {
                    (worktree, patch) = await Sources.FromRefsAsync(repo, o.Base!, o.Head!).ConfigureAwait(false);
                    root = worktree;
                }

                var change = ChangeSet.FromPatch(root, patch, title, body);
                var noKey = !o.Offline && !(chain ?? Providers.DefaultChain()).Any(p => p.SupportsToolCalls && p.IsConfigured);
                var mode = o.Offline || noKey ? "offline" : null;
                var model = ReviewModels.Create(mode);
                if (o.Tests)
                    await stderr.WriteLineAsync("Uyarı: --tests PR kodunu bu makinede derleyip çalıştırır. Güvenmediğiniz PR'larda yalnız tek kullanımlık bir ortamda kullanın.").ConfigureAwait(false);
                var pipeline = new ReviewPipeline(model, new PipelineOptions(
                    o.Analyzers, o.Tests, o.Scope,
                    new ReviewOptions(Filter: new FindingFilterOptions(MaxComments: o.MaxComments)), TrustBuild: o.TrustBuild),
                    ReviewModels.CreateForTests(mode));
                var result = await pipeline.RunAsync(change).ConfigureAwait(false);
                if (noKey) result = result with { Warnings = [NoKey, .. result.Warnings] };

                var text = o.Format switch
                {
                    "json" => Output.Json(result),
                    "sarif" => Output.Sarif(result),
                    _ => Output.Markdown(result),
                };
                if (o.Out is not null) await File.WriteAllTextAsync(o.Out, text).ConfigureAwait(false);
                else await stdout.WriteLineAsync(text).ConfigureAwait(false);

                if (o.Post && pr is not null && headSha is not null)
                    return await PostAsync(repo, pr, result, headSha, stdout, stderr, stdin, interactive).ConfigureAwait(false);
                return 0;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or DiffFormatException or ArgumentException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                await stderr.WriteLineAsync(Output.ForConsole("prr: " + Output.Printable(ex.Message))).ConfigureAwait(false);
                return 1;
            }
            finally
            {
                if (worktree is not null)
                {
                    await Sources.RemoveWorktreeAsync(repo, worktree).ConfigureAwait(false);
                    if (Directory.Exists(worktree))
                        await stderr.WriteLineAsync($"prr: geçici klasör silinemedi, elle silebilirsiniz: {worktree}").ConfigureAwait(false);
                }
            }
        }

        internal static async Task<int> PostAsync(string repo, PrRef pr, PipelineResult result, string headSha, TextWriter stdout, TextWriter stderr, TextReader stdin, bool interactive,
            Func<string, PrRef, string, Task>? post = null)
        {
            if (result.Review.Kept.Count == 0)
            {
                await stdout.WriteLineAsync("Gönderilecek bulgu yok; PR'a yorum yazılmadı.").ConfigureAwait(false);
                return 0;
            }
            if (!interactive)
            {
                await stderr.WriteLineAsync("--post etkileşimli onay ister; girdi yönlendirildiği için gönderilmedi.").ConfigureAwait(false);
                return 3;
            }
            await stdout.WriteLineAsync($"{pr.Owner}/{pr.Repo}#{pr.Number} PR'ına {result.Review.Kept.Count} satır yorumu içeren bir inceleme (COMMENT, onay değil) gönderilecek:").ConfigureAwait(false);
            var review = Output.GitHubReview(result, headSha);
            await stdout.WriteLineAsync("  " + review["body"]).ConfigureAwait(false);
            foreach (var c in review["comments"]!.AsArray())
            {
                await stdout.WriteLineAsync($"\n  - {Output.PathText(c!["path"]!.GetValue<string>())}:{c["line"]}").ConfigureAwait(false);
                foreach (var line in c["body"]!.GetValue<string>().Split('\n'))
                    await stdout.WriteLineAsync("    | " + line).ConfigureAwait(false);
            }
            await stdout.WriteLineAsync().ConfigureAwait(false);
            await stdout.WriteAsync("Göndermek için 'evet' yazın: ").ConfigureAwait(false);
            var answer = (await stdin.ReadLineAsync().ConfigureAwait(false))?.Trim();
            if (!string.Equals(answer, "evet", StringComparison.OrdinalIgnoreCase))
            {
                await stdout.WriteLineAsync("Gönderilmedi.").ConfigureAwait(false);
                return 0;
            }
            await (post ?? ((r, p, j) => Sources.PostReviewAsync(r, p, j)))(repo, pr, review.ToJsonString()).ConfigureAwait(false);
            await stdout.WriteLineAsync("İnceleme gönderildi.").ConfigureAwait(false);
            return 0;
        }
    }
}
