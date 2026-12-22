using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.AI;
using PrReview.Agent;
using PrReview.Cli;
using PrReview.Core;

namespace Tarayici;

/// <summary>The review pipeline with the compiler in the page. The model's answers are a recording; everything that checks them runs now.</summary>
[SupportedOSPlatform("browser")]
public static partial class ReviewInBrowser
{
    private const string Repo = "/depo";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static List<MetadataReference>? _known;

    [JSExport]
    internal static void Start()
    {
        var self = typeof(ReviewInBrowser).Assembly;
        foreach (var name in self.GetManifestResourceNames().Where(n => n.StartsWith("depo/", StringComparison.Ordinal)))
        {
            Directory.CreateDirectory(Path.GetDirectoryName("/" + name)!);
            using var source = self.GetManifestResourceStream(name)!;
            using var target = File.Create("/" + name);
            source.CopyTo(target);
        }
        CodeContext.References = () => _known ??= [.. self.GetManifestResourceNames().Where(n => n.StartsWith("ref/", StringComparison.Ordinal)).Select(n =>
        {
            using var s = self.GetManifestResourceStream(n)!;
            return (MetadataReference)MetadataReference.CreateFromStream(s);
        })];
    }

    /// <param name="recording">What a model answered to this change, or an empty text for the analyzers alone.</param>
    [JSExport]
    internal static async Task<string> Review(string patch, string title, string recording)
    {
        var change = ChangeSet.FromPatch(Repo, patch, title);
        using IChatClient model = recording.Length > 0 ? new RecordedModel(JsonSerializer.Deserialize<Recording>(recording, Recording.Json)!) : new OfflineReviewClient();
        var r = await new ReviewPipeline(model, new PipelineOptions(AnalyzerMode.InProcess, SourceScope: "bench")).RunAsync(change);
        object Of(Finding f) => new { yol = f.Path, satir = f.Line, onem = f.Severity.ToString(), tur = string.Join(", ", f.AllCategories), metin = f.Message, kanit = f.Evidence, oneri = f.Suggestion, guven = f.Confidence, kaynak = f.Source };
        return JsonSerializer.Serialize(new
        {
            dosyalar = change.Files.Select(f => new
            {
                yol = f.Path, tur = f.Kind.ToString(),
                parcalar = f.Hunks.Select(h => new { baslik = h.Section, satirlar = h.Lines.Select(l => new { tur = l.Kind.ToString(), eski = l.OldLine, yeni = l.NewLine, metin = l.Text }) }),
            }),
            tutulan = r.Review.Kept.Select(Of),
            atilan = r.Review.Rejected.Select(x => new { bulgu = Of(x.Finding), neden = x.Reason.ToString() }),
            araclar = r.Review.ToolsCalled,
            uyarilar = r.Warnings,
            sinyaller = r.Review.InjectionSignals,
            hata = r.Review.Error,
            analizMs = Math.Round(r.AnalyzerTime.TotalMilliseconds),
            toplamMs = Math.Round(r.Elapsed.TotalMilliseconds),
        }, Json);
    }
}
