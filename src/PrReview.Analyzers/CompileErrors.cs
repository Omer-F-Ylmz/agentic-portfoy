using Microsoft.CodeAnalysis;
using PrReview.Core;

namespace PrReview.Analyzers;

/// <summary>
/// A file that compiled before the change and does not compile after it. A new syntax error is always real. Any other error is
/// believed only if the old file had none: without all packages at hand the compiler misses types in healthy code as well.
/// </summary>
public static class CompileErrors
{
    public static async Task<IReadOnlyList<Finding>> CollectAsync(DiffIndex index, CodeContext before, CodeContext head, Func<string, IReadOnlyList<string>?> newFileLines, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(head);
        var found = new List<AnalyzerDiagnostic>();
        foreach (var file in index.Files.Where(f => f.NewPath is not null && !f.IsBinary))
        {
            var path = DiffIndex.Normalize(file.NewPath!);
            if (head.GetDocument(path) is not { } now) continue;
            var then = file.OldPath is null ? null : before.GetDocument(file.OldPath);
            var errors = await ErrorsAsync(now, syntaxOnly: true, ct).ConfigureAwait(false);
            var syntax = errors.Count > 0;
            if (!syntax && then is not null) errors = await ErrorsAsync(now, syntaxOnly: false, ct).ConfigureAwait(false);
            if (errors.Count == 0 || (then is not null && (await ErrorsAsync(then, syntax, ct).ConfigureAwait(false)).Count > 0)) continue;
            found.AddRange(errors.Select(d => new AnalyzerDiagnostic(d.Id, "error", d.GetMessage(System.Globalization.CultureInfo.InvariantCulture), path, d.Location.GetLineSpan().StartLinePosition.Line + 1, "roslyn-inproc")));
        }
        return ToFindings(found, index, newFileLines);
    }

    private static async Task<IReadOnlyList<Diagnostic>> ErrorsAsync(Document doc, bool syntaxOnly, CancellationToken ct)
    {
        IEnumerable<Diagnostic> all = syntaxOnly
            ? (await doc.GetSyntaxTreeAsync(ct).ConfigureAwait(false))?.GetDiagnostics(ct) ?? []
            : (await doc.GetSemanticModelAsync(ct).ConfigureAwait(false))?.GetDiagnostics(cancellationToken: ct) ?? [];
        return [.. all.Where(d => d.Severity == DiagnosticSeverity.Error && d.Id.StartsWith("CS", StringComparison.Ordinal)).OrderBy(d => d.Location.SourceSpan.Start)];
    }

    /// <summary>One finding per file: the first error is the cause, and the ones after it are mostly its echo.</summary>
    public static IReadOnlyList<Finding> ToFindings(IEnumerable<AnalyzerDiagnostic> errors, DiffIndex index, Func<string, IReadOnlyList<string>?> newFileLines)
    {
        ArgumentNullException.ThrowIfNull(errors);
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(newFileLines);
        var result = new List<Finding>();
        foreach (var file in errors.Where(e => e.Level == "error" && e.Id.StartsWith("CS", StringComparison.Ordinal)).GroupBy(e => DiffIndex.Normalize(e.Path)))
        {
            var first = file.MinBy(e => e.Line)!;
            if (newFileLines(file.Key) is not { } lines) continue;
            // A missing brace is reported at the end of the file, far from the change that took it away.
            var line = index.CommentableLines(file.Key)
                .Where(n => n >= 1 && n <= lines.Count && lines[n - 1].Count(c => !char.IsWhiteSpace(c)) >= 3)
                .OrderBy(n => Math.Abs(n - first.Line)).ThenByDescending(n => n).Cast<int?>().FirstOrDefault();
            if (line is not { } at) continue;
            var count = file.Select(e => (e.Id, e.Line)).Distinct().Count();
            result.Add(new Finding(file.Key, at, Severity.High, "correctness",
                $"Bu değişiklikten sonra dosya derlenmiyor. {first.Id}, satır {first.Line}: {CompilerWords.Of(first.Id, first.Message)}" + (count > 1 ? $" Ardından gelen {count - 1} hata da var." : ""), lines[at - 1].Trim(), null, 0.95, "analyzer"));
        }
        return result;
    }
}

/// <summary>The compiler speaks English here. These are the messages a reader meets most often.</summary>
internal static class CompilerWords
{
    private static readonly Dictionary<string, string> Plain = new(StringComparer.Ordinal)
    {
        ["CS0162"] = "Bu satıra hiçbir zaman ulaşılmaz.", ["CS0165"] = "Değişken, değeri verilmeden kullanılıyor.", ["CS0161"] = "Metodun her yolu bir değer döndürmüyor.", ["CS0252"] = "Karşılaştırma değere değil nesnenin kendisine bakıyor; sol tarafı dönüştürün.",
        ["CS0253"] = "Karşılaştırma değere değil nesnenin kendisine bakıyor; sağ tarafı dönüştürün.", ["CS0642"] = "Boş deyim: noktalı virgül yanlışlıkla konmuş olabilir.", ["CS0665"] = "Koşulun içinde atama var; == mi demek istediniz?",
        ["CS1001"] = "Bir ad bekleniyor.", ["CS1002"] = "; bekleniyor.", ["CS1022"] = "Dosya burada bitmeliydi; fazladan bir ayraç olabilir.", ["CS1026"] = ") bekleniyor.", ["CS1513"] = "} bekleniyor.", ["CS1514"] = "{ bekleniyor.", ["CS1525"] = "Bu ifade burada olamaz.",
        ["CS1717"] = "Değişken kendisine atanıyor.", ["CS1718"] = "Değişken kendisiyle karşılaştırılıyor.", ["CS4014"] = "Bu çağrı beklenmiyor; sonucu ve hatası kaybolur.", ["CS8803"] = "Sınıfların dışındaki kod, tanımlardan önce gelmeli.",
        ["CS8600"] = "Boş olabilecek bir değer, boş olamayacak bir türe çevriliyor.", ["CS8601"] = "Boş olabilecek bir değer atanıyor.", ["CS8602"] = "Boş olabilecek bir değerin üyesine erişiliyor.", ["CS8603"] = "Boş olabilecek bir değer döndürülüyor.",
        ["CS8604"] = "Boş olabilecek bir değer, boş kabul etmeyen bir parametreye veriliyor.", ["CS8618"] = "Boş olamayacak alan, kurucu bittiğinde değer almamış oluyor.", ["CS8625"] = "null, boş olamayacak bir türe veriliyor.", ["CS8629"] = "Değeri olmayabilir; .Value hata fırlatır.",
    };

    /// <summary>The names in quotes come from the code and stay as they are.</summary>
    private static readonly Dictionary<string, Func<string[], string>> Named = new(StringComparer.Ordinal)
    {
        ["CS0103"] = n => $"‘{n[0]}’ diye bir ad yok.", ["CS0246"] = n => $"‘{n[0]}’ türü bulunamadı.", ["CS1061"] = n => $"‘{n[0]}’ içinde ‘{n[1]}’ yok.", ["CS0117"] = n => $"‘{n[0]}’ içinde ‘{n[1]}’ yok.",
        ["CS0029"] = n => $"‘{n[0]}’ türü ‘{n[1]}’ türüne dönüşmez.", ["CS0266"] = n => $"‘{n[0]}’ türü ‘{n[1]}’ türüne kendiliğinden dönüşmez.", ["CS0128"] = n => $"‘{n[0]}’ bu kapsamda zaten tanımlı.", ["CS0019"] = n => $"‘{n[0]}’ işlemi ‘{n[1]}’ ile ‘{n[2]}’ arasında yapılamaz.",
        ["CS1003"] = n => $"‘{n[0]}’ bekleniyor.", ["CS1501"] = n => $"‘{n[0]}’ bu sayıda parametre almaz.", ["CS7036"] = n => $"‘{n[0]}’ parametresi verilmemiş.", ["CS0111"] = n => $"‘{n[1]}’ aynı parametrelerle zaten tanımlı.",
    };

    public static string Of(string id, string message)
    {
        if (Plain.TryGetValue(id, out var plain)) return plain;
        if (!Named.TryGetValue(id, out var named)) return message;
        var names = System.Text.RegularExpressions.Regex.Matches(message, "'([^']+)'").Select(m => m.Groups[1].Value).ToArray();
        try
        {
            return named(names);
        }
        catch (IndexOutOfRangeException)
        {
            return message;
        }
    }
}
