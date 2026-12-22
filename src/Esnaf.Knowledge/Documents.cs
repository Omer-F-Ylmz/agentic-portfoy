using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;

namespace Esnaf.Knowledge;

public sealed record Section(string Heading, string Text);

public sealed record SourceDocument(string SourceId, string Title, IReadOnlyList<Section> Sections);

public sealed record Chunk(string Id, string SourceId, string Heading, string Text, bool Suspicious);

public static partial class DocumentLoader
{
    public const long MaxFileBytes = 5 * 1024 * 1024;
    public static readonly string[] Extensions = [".md", ".txt", ".pdf"];

    public static SourceDocument Load(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("Belge bulunamadı.", path);
        if (info.Length > MaxFileBytes) throw new InvalidDataException("Belge 5 MB sınırını aşıyor.");
        var ext = info.Extension.ToLowerInvariant();
        var id = info.Name;
        return ext switch
        {
            ".md" => FromMarkdown(id, ReadText(path)),
            ".txt" => FromPlain(id, ReadText(path)),
            ".pdf" => FromPdf(id, path),
            _ => throw new NotSupportedException("Desteklenen türler: .md, .txt, .pdf")
        };
    }

    private static string ReadText(string path)
    {
        var text = File.ReadAllText(path, Encoding.UTF8);
        return text.Length > MaxTextChars ? throw new InvalidDataException("Belgedeki metin sınırı aşıyor.") : text;
    }

    public static SourceDocument FromMarkdown(string sourceId, string markdown)
    {
        var sections = new List<Section>();
        var stack = new List<string>();
        var title = Path.GetFileNameWithoutExtension(sourceId);
        var buf = new StringBuilder();
        void Flush()
        {
            var text = buf.ToString().Trim();
            if (text.Length > 0) sections.Add(new Section(string.Join(" > ", stack), text));
            buf.Clear();
        }
        foreach (var raw in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            var m = HeadingRegex().Match(raw);
            if (m.Success)
            {
                Flush();
                var level = m.Groups[1].Length;
                var text = m.Groups[2].Value.Trim();
                if (level == 1 && sections.Count == 0 && stack.Count == 0) title = text;
                while (stack.Count >= level) stack.RemoveAt(stack.Count - 1);
                while (stack.Count < level - 1) stack.Add("");
                stack.Add(text);
                continue;
            }
            buf.AppendLine(raw);
        }
        Flush();
        return new SourceDocument(sourceId, title, sections.Select(s => s with { Heading = s.Heading.Trim(' ', '>') }).ToList());
    }

    public static SourceDocument FromPlain(string sourceId, string text)
    {
        var paragraphs = ParagraphSplit().Split(text.Replace("\r\n", "\n")).Select(p => p.Trim()).Where(p => p.Length > 0);
        return new SourceDocument(sourceId, Path.GetFileNameWithoutExtension(sourceId), [new Section("", string.Join("\n\n", paragraphs))]);
    }

    public const int MaxPdfPages = 200;
    public const int MaxTextChars = 1_000_000;

    /// <summary>All compressed streams of a PDF together may not unpack to more than this.</summary>
    public const long MaxPdfUnpackedBytes = 100L * 1024 * 1024;

    /// <summary>
    /// Unpacks every Flate stream to nowhere and counts. A few megabytes can hide gigabytes, and the PDF library would load
    /// them into memory before any page or text limit applies.
    /// </summary>
    internal static void RejectCompressionBombs(byte[] pdf)
    {
        long total = 0;
        var buffer = new byte[64 * 1024];
        var at = 0;
        while (at < pdf.Length)
        {
            var i = pdf.AsSpan(at).IndexOf("stream"u8);
            if (i < 0) return;
            var start = at + i + 6;
            at = start;
            if (i >= 3 && pdf.AsSpan(start - 9, 3).SequenceEqual("end"u8)) continue;
            if (start < pdf.Length && pdf[start] == '\r') start++;
            if (start < pdf.Length && pdf[start] == '\n') start++;
            if (start + 2 > pdf.Length || (pdf[start] & 0x0F) != 8 || ((pdf[start] << 8) + pdf[start + 1]) % 31 != 0) continue;
            Stream layer = new MemoryStream(pdf, start, pdf.Length - start, writable: false);
            for (var depth = 0; depth < 4; depth++)
            {
                using var kept = new MemoryStream();
                using (var zip = new System.IO.Compression.ZLibStream(layer, System.IO.Compression.CompressionMode.Decompress))
                {
                    try
                    {
                        int n;
                        while ((n = zip.Read(buffer)) > 0)
                        {
                            total += n;
                            if (total > MaxPdfUnpackedBytes) throw new InvalidDataException("PDF açıldığında izin verilen boyutu aşıyor.");
                            if (kept.Length < MaxFileBytes * 2) kept.Write(buffer, 0, n);
                        }
                    }
                    catch (InvalidDataException) when (total <= MaxPdfUnpackedBytes)
                    {
                    }
                }
                var inner = kept.ToArray();
                if (inner.Length < 2 || (inner[0] & 0x0F) != 8 || ((inner[0] << 8) + inner[1]) % 31 != 0) break;
                layer = new MemoryStream(inner, writable: false);
            }
        }
    }

    public static SourceDocument FromPdf(string sourceId, string path)
    {
        RejectCompressionBombs(File.ReadAllBytes(path));
        using var pdf = PdfDocument.Open(path);
        if (pdf.NumberOfPages > MaxPdfPages) throw new InvalidDataException($"PDF en fazla {MaxPdfPages} sayfa olabilir.");
        var sections = new List<Section>();
        var total = 0;
        foreach (var page in pdf.GetPages())
        {
            var text = page.Text.Trim();
            total += text.Length;
            if (total > MaxTextChars) throw new InvalidDataException("Belgedeki metin sınırı aşıyor.");
            if (text.Length > 0) sections.Add(new Section($"Sayfa {page.Number.ToString(CultureInfo.InvariantCulture)}", text));
        }
        return new SourceDocument(sourceId, Path.GetFileNameWithoutExtension(sourceId), sections);
    }

    [GeneratedRegex(@"^(#{1,6})\s+(.+)$")]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"\n\s*\n")]
    private static partial Regex ParagraphSplit();
}

public static partial class Chunker
{
    public const int MinChars = 500;
    public const int MaxChars = 800;
    public const double Overlap = 0.15;

    public static IReadOnlyList<Chunk> Split(SourceDocument doc)
    {
        var chunks = new List<Chunk>();
        foreach (var section in doc.Sections)
        {
            var slug = Slug(section.Heading.Length > 0 ? section.Heading.Split(" > ")[^1] : "metin");
            var pieces = Pieces(section.Text);
            for (var i = 0; i < pieces.Count; i++)
            {
                var id = pieces.Count == 1 ? $"{doc.SourceId}#{slug}" : $"{doc.SourceId}#{slug}-{i + 1}";
                var suspicious = Omer.AgentKit.Untrusted.DetectInjectionSignals(pieces[i]).Count > 0;
                chunks.Add(new Chunk(Unique(chunks, id), doc.SourceId, section.Heading, pieces[i], suspicious));
            }
        }
        return chunks;
    }

    public static IReadOnlyList<string> Pieces(string text)
    {
        text = Whitespace().Replace(text.Trim(), " ");
        if (text.Length <= MaxChars) return text.Length == 0 ? [] : [text];
        var sentences = SentenceSplit().Split(text).Where(s => s.Length > 0).SelectMany(HardWrap).ToList();
        var result = new List<string>();
        var current = new List<string>();
        var length = 0;
        foreach (var s in sentences)
        {
            if (length > 0 && length + 1 + s.Length > MaxChars && length >= MinChars / 2)
            {
                result.Add(string.Join(' ', current));
                var keep = new List<string>();
                var kept = 0;
                for (var i = current.Count - 1; i >= 0 && kept + current[i].Length <= MaxChars * Overlap; i--)
                {
                    keep.Insert(0, current[i]);
                    kept += current[i].Length + 1;
                }
                current = keep;
                length = Math.Max(0, kept - 1);
            }
            current.Add(s);
            length += (length > 0 ? 1 : 0) + s.Length;
        }
        if (current.Count > 0)
        {
            var tail = string.Join(' ', current);
            if (result.Count > 0 && tail.Length < MinChars / 3 && result[^1].Length + tail.Length + 1 <= MaxChars * 1.25)
                result[^1] = result[^1] + " " + tail;
            else
                result.Add(tail);
        }
        return result;
    }

    private static IEnumerable<string> HardWrap(string sentence)
    {
        if (sentence.Length <= MaxChars) { yield return sentence; yield break; }
        var words = sentence.Split(' ');
        var sb = new StringBuilder();
        foreach (var w in words)
        {
            if (sb.Length > 0 && sb.Length + 1 + w.Length > MaxChars)
            {
                yield return sb.ToString();
                sb.Clear();
            }
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(w.Length > MaxChars ? w[..MaxChars] : w);
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    public static string Slug(string text)
    {
        var map = new Dictionary<char, char> { ['ç'] = 'c', ['ğ'] = 'g', ['ı'] = 'i', ['ö'] = 'o', ['ş'] = 's', ['ü'] = 'u', ['â'] = 'a', ['î'] = 'i', ['û'] = 'u' };
        var lower = text.ToLower(new CultureInfo("tr-TR"));
        var sb = new StringBuilder();
        foreach (var c in lower)
        {
            var ch = map.GetValueOrDefault(c, c);
            if (char.IsAsciiLetterOrDigit(ch)) sb.Append(ch);
            else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        }
        var s = sb.ToString().Trim('-');
        return s.Length == 0 ? "bolum" : s.Length > 48 ? s[..48].TrimEnd('-') : s;
    }

    private static string Unique(List<Chunk> existing, string id)
    {
        if (existing.All(c => c.Id != id)) return id;
        for (var n = 2; ; n++)
            if (existing.All(c => c.Id != $"{id}~{n}")) return $"{id}~{n}";
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"(?<=[.!?…])\s+")]
    private static partial Regex SentenceSplit();
}
