using System.Globalization;
using System.Text;

namespace PrReview.Core;

public enum FileChangeKind { Modified, Added, Deleted, Renamed, Copied }

public enum LineKind { Context, Added, Deleted }

public sealed record DiffLine(LineKind Kind, string Text, int? OldLine, int? NewLine, bool NoNewlineAtEnd = false);

public sealed class DiffHunk
{
    public int OldStart { get; init; }
    public int OldCount { get; init; }
    public int NewStart { get; init; }
    public int NewCount { get; init; }
    public string Section { get; init; } = "";
    public List<DiffLine> Lines { get; } = [];
}

public sealed class FileDiff
{
    public string? OldPath { get; set; }
    public string? NewPath { get; set; }
    public FileChangeKind Kind { get; set; } = FileChangeKind.Modified;
    public bool IsBinary { get; set; }
    public int? Similarity { get; set; }
    public string? OldMode { get; set; }
    public string? NewMode { get; set; }
    public List<DiffHunk> Hunks { get; } = [];

    public string Path => NewPath ?? OldPath ?? "";
    public int AddedCount => Hunks.Sum(h => h.Lines.Count(l => l.Kind == LineKind.Added));
    public int DeletedCount => Hunks.Sum(h => h.Lines.Count(l => l.Kind == LineKind.Deleted));
}

public sealed class DiffFormatException(string message, int lineNumber)
    : FormatException($"{message} (satır {lineNumber})")
{
    public int LineNumber { get; } = lineNumber;
}

public sealed record DiffLimits(int MaxChars = 20_000_000, int MaxFiles = 3_000, int MaxLinesPerFile = 200_000)
{
    public static DiffLimits Default { get; } = new();
}

public static class UnifiedDiffParser
{
    public static IReadOnlyList<FileDiff> Parse(string text, DiffLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        limits ??= DiffLimits.Default;
        if (text.Length > limits.MaxChars)
            throw new DiffFormatException($"Diff çok büyük ({text.Length} karakter, sınır {limits.MaxChars})", 0);

        var lines = new List<string>(text.Split('\n'));
        if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        if (lines.Count > 0 && lines.TrueForAll(l => l.EndsWith('\r')))
            for (var k = 0; k < lines.Count; k++) lines[k] = lines[k][..^1];

        var files = new List<FileDiff>();
        FileDiff? current = null;
        var sawPaths = false;
        var lineCount = 0;

        void Finish()
        {
            if (current is null) return;
            if (current.Kind == FileChangeKind.Modified && current.OldPath is not null && current.NewPath is not null
                && current.OldPath != current.NewPath)
                current.Kind = FileChangeKind.Renamed;
            files.Add(current);
            if (files.Count > limits.MaxFiles)
                throw new DiffFormatException($"Diff çok fazla dosya içeriyor (sınır {limits.MaxFiles})", 0);
            current = null;
        }

        var i = 0;
        while (i < lines.Count)
        {
            var l = lines[i];
            if (l.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                Finish();
                current = new FileDiff();
                sawPaths = false;
                lineCount = 0;
                (current.OldPath, current.NewPath) = ParseGitHeader(l["diff --git ".Length..].TrimEnd('\r'));
                i++;
                continue;
            }
            if (l.StartsWith("--- ", StringComparison.Ordinal) && i + 1 < lines.Count
                && lines[i + 1].StartsWith("+++ ", StringComparison.Ordinal))
            {
                if (current is null || sawPaths || current.Hunks.Count > 0)
                {
                    Finish();
                    current = new FileDiff();
                    lineCount = 0;
                }
                sawPaths = true;
                var oldP = ParseMarkerPath(l[4..]);
                var newP = ParseMarkerPath(lines[i + 1][4..]);
                var keepHeaderPaths = current.Kind is FileChangeKind.Renamed or FileChangeKind.Copied;
                if (oldP is null) { current.Kind = FileChangeKind.Added; current.OldPath = null; }
                else if (!keepHeaderPaths) current.OldPath = oldP;
                if (newP is null) { current.Kind = FileChangeKind.Deleted; current.NewPath = null; }
                else if (!keepHeaderPaths) current.NewPath = newP;
                i += 2;
                continue;
            }
            if (l.StartsWith("@@ ", StringComparison.Ordinal))
            {
                if (current is null) throw new DiffFormatException("Dosya başlığı olmadan hunk", i + 1);
                var hunk = ParseHunkHeader(l.TrimEnd('\r'), i + 1);
                if (current.Hunks.Count > 0)
                {
                    var prev = current.Hunks[^1];
                    if (hunk.NewStart < prev.NewStart + prev.NewCount || hunk.OldStart < prev.OldStart + prev.OldCount)
                        throw new DiffFormatException("Hunk'lar sıralı değil ya da çakışıyor", i + 1);
                }
                i++;
                int oldLn = hunk.OldStart, newLn = hunk.NewStart, oldRem = hunk.OldCount, newRem = hunk.NewCount;
                while (oldRem > 0 || newRem > 0)
                {
                    if (i >= lines.Count) throw new DiffFormatException("Hunk yarım kalmış", i);
                    var hl = lines[i];
                    var tag = hl.Length == 0 ? ' ' : hl[0];
                    var body = hl.Length == 0 ? "" : hl[1..];
                    switch (tag)
                    {
                        case ' ' when oldRem > 0 && newRem > 0:
                            hunk.Lines.Add(new DiffLine(LineKind.Context, body, oldLn++, newLn++));
                            oldRem--; newRem--;
                            break;
                        case '-' when oldRem > 0:
                            hunk.Lines.Add(new DiffLine(LineKind.Deleted, body, oldLn++, null));
                            oldRem--;
                            break;
                        case '+' when newRem > 0:
                            hunk.Lines.Add(new DiffLine(LineKind.Added, body, null, newLn++));
                            newRem--;
                            break;
                        case '\\':
                            MarkNoNewline(hunk, i + 1);
                            break;
                        default:
                            throw new DiffFormatException("Hunk satır sayıları başlıkla uyuşmuyor", i + 1);
                    }
                    i++;
                    if (++lineCount > limits.MaxLinesPerFile)
                        throw new DiffFormatException($"Dosya diff'i çok uzun (sınır {limits.MaxLinesPerFile})", i);
                }
                if (i < lines.Count && lines[i].StartsWith('\\'))
                {
                    MarkNoNewline(hunk, i + 1);
                    i++;
                }
                current.Hunks.Add(hunk);
                continue;
            }
            if (current is not null && current.Hunks.Count == 0)
                ApplyExtendedHeader(current, l.TrimEnd('\r'), lines, ref i);
            i++;
        }
        Finish();
        return files;
    }

    private static void MarkNoNewline(DiffHunk hunk, int lineNo)
    {
        if (hunk.Lines.Count == 0) throw new DiffFormatException("'\\ No newline' işaretinden önce satır yok", lineNo);
        hunk.Lines[^1] = hunk.Lines[^1] with { NoNewlineAtEnd = true };
    }

    private static void ApplyExtendedHeader(FileDiff f, string l, List<string> lines, ref int i)
    {
        if (l.StartsWith("new file mode ", StringComparison.Ordinal))
        { f.Kind = FileChangeKind.Added; f.NewMode = l[14..]; f.OldPath = null; }
        else if (l.StartsWith("deleted file mode ", StringComparison.Ordinal))
        { f.Kind = FileChangeKind.Deleted; f.OldMode = l[18..]; f.NewPath = null; }
        else if (l.StartsWith("old mode ", StringComparison.Ordinal)) f.OldMode = l[9..];
        else if (l.StartsWith("new mode ", StringComparison.Ordinal)) f.NewMode = l[9..];
        else if (l.StartsWith("similarity index ", StringComparison.Ordinal))
            f.Similarity = int.TryParse(l[17..].TrimEnd('%'), NumberStyles.None, CultureInfo.InvariantCulture, out var s) ? s : null;
        else if (l.StartsWith("rename from ", StringComparison.Ordinal)) { f.Kind = FileChangeKind.Renamed; f.OldPath = Unquote(l[12..]); }
        else if (l.StartsWith("rename to ", StringComparison.Ordinal)) { f.Kind = FileChangeKind.Renamed; f.NewPath = Unquote(l[10..]); }
        else if (l.StartsWith("copy from ", StringComparison.Ordinal)) { f.Kind = FileChangeKind.Copied; f.OldPath = Unquote(l[10..]); }
        else if (l.StartsWith("copy to ", StringComparison.Ordinal)) { f.Kind = FileChangeKind.Copied; f.NewPath = Unquote(l[8..]); }
        else if (l.StartsWith("Binary files ", StringComparison.Ordinal)) f.IsBinary = true;
        else if (l == "GIT binary patch")
        {
            f.IsBinary = true;
            while (i + 1 < lines.Count && !lines[i + 1].StartsWith("diff --git ", StringComparison.Ordinal)) i++;
        }
    }

    private static DiffHunk ParseHunkHeader(string l, int lineNo)
    {
        var end = l.IndexOf(" @@", 3, StringComparison.Ordinal);
        if (end < 0) throw new DiffFormatException("Geçersiz hunk başlığı", lineNo);
        var parts = l[3..end].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || parts[0].Length < 2 || parts[1].Length < 2 || parts[0][0] != '-' || parts[1][0] != '+')
            throw new DiffFormatException("Geçersiz hunk başlığı", lineNo);
        var (os, oc) = ParseRange(parts[0][1..], lineNo);
        var (ns, nc) = ParseRange(parts[1][1..], lineNo);
        var section = l.Length > end + 3 ? l[(end + 3)..].TrimStart() : "";
        return new DiffHunk { OldStart = os, OldCount = oc, NewStart = ns, NewCount = nc, Section = section };
    }

    private static (int Start, int Count) ParseRange(string s, int lineNo)
    {
        var comma = s.IndexOf(',', StringComparison.Ordinal);
        var startText = comma < 0 ? s : s[..comma];
        var countText = comma < 0 ? "1" : s[(comma + 1)..];
        if (!int.TryParse(startText, NumberStyles.None, CultureInfo.InvariantCulture, out var start)
            || !int.TryParse(countText, NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            || count > 10_000_000 || start > 100_000_000)
            throw new DiffFormatException("Geçersiz hunk aralığı", lineNo);
        return (start, count);
    }

    private static (string? Old, string? New) ParseGitHeader(string rest)
    {
        if (rest.StartsWith('"'))
        {
            var (first, used) = ReadQuoted(rest, 0);
            var second = rest[used..].TrimStart();
            return (StripSide(first, 'a'), StripSide(second.StartsWith('"') ? ReadQuoted(second, 0).Value : second, 'b'));
        }
        var quoteAt = rest.IndexOf(" \"", StringComparison.Ordinal);
        if (quoteAt > 0)
            return (StripSide(rest[..quoteAt], 'a'), StripSide(ReadQuoted(rest, quoteAt + 1).Value, 'b'));

        // "a/<name> b/<name>": both names are the same unless a rename line follows, so the split can only be in the middle.
        var middle = rest.Length / 2;
        if (rest.Length > 5 && rest.Length % 2 == 1 && rest.AsSpan(middle).StartsWith(" b/", StringComparison.Ordinal)
            && rest.AsSpan(2, middle - 2).SequenceEqual(rest.AsSpan(middle + 3)))
            return (rest[2..middle], rest[(middle + 3)..]);
        var split = rest.IndexOf(" b/", StringComparison.Ordinal);
        if (split >= 0)
            return (StripSide(rest[..split], 'a'), StripSide(rest[(split + 1)..], 'b'));
        var sp = rest.IndexOf(' ', StringComparison.Ordinal);
        return sp < 0 ? (rest, rest) : (rest[..sp], rest[(sp + 1)..]);
    }

    private static string? ParseMarkerPath(string s)
    {
        s = s.TrimEnd('\r');
        if (s.StartsWith('"')) return StripAnySide(ReadQuoted(s, 0).Value);
        var tab = s.IndexOf('\t', StringComparison.Ordinal);
        if (tab >= 0) s = s[..tab];
        return StripAnySide(s);
    }

    private static string? StripAnySide(string s)
    {
        if (s == "/dev/null") return null;
        return s.StartsWith("a/", StringComparison.Ordinal) || s.StartsWith("b/", StringComparison.Ordinal) ? s[2..] : s;
    }

    private static string Unquote(string s) => s.StartsWith('"') ? ReadQuoted(s, 0).Value : s;

    private static string StripSide(string s, char side) =>
        s.Length > 2 && s[0] == side && s[1] == '/' ? s[2..] : s;

    internal static (string Value, int Used) ReadQuoted(string s, int start)
    {
        if (start >= s.Length || s[start] != '"') return (s[start..], s.Length);
        var bytes = new List<byte>();
        var k = start + 1;
        Span<byte> buf = stackalloc byte[4];
        while (k < s.Length)
        {
            var c = s[k];
            if (c == '"') return (Encoding.UTF8.GetString(bytes.ToArray()), k + 1);
            if (c == '\\' && k + 1 < s.Length)
            {
                var e = s[k + 1];
                if (e is >= '0' and <= '3' && k + 3 < s.Length
                    && s[k + 2] is >= '0' and <= '7' && s[k + 3] is >= '0' and <= '7')
                {
                    bytes.Add((byte)Convert.ToInt32(s.Substring(k + 1, 3), 8));
                    k += 4;
                    continue;
                }
                bytes.Add((byte)(e switch
                {
                    'n' => '\n', 't' => '\t', 'r' => '\r', 'a' => '\a', 'b' => '\b', 'f' => '\f', 'v' => '\v',
                    _ => e,
                }));
                k += 2;
                continue;
            }
            var n = Encoding.UTF8.GetBytes(s.AsSpan(k, char.IsHighSurrogate(c) && k + 1 < s.Length ? 2 : 1), buf);
            for (var b = 0; b < n; b++) bytes.Add(buf[b]);
            k += char.IsHighSurrogate(c) && k + 1 < s.Length ? 2 : 1;
        }
        throw new DiffFormatException("Kapanmayan tırnaklı yol", 0);
    }
}

public sealed class DiffIndex
{
    private readonly Dictionary<string, FileDiff> _byPath = new(StringComparer.Ordinal);

    public DiffIndex(IEnumerable<FileDiff> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        foreach (var f in files)
            if (f.NewPath is not null) _byPath[Normalize(f.NewPath)] = f;
        Files = [.. _byPath.Values];
    }

    public IReadOnlyList<FileDiff> Files { get; }

    public static string Normalize(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var p = path.Replace('\\', '/');
        while (p.StartsWith("./", StringComparison.Ordinal)) p = p[2..];
        return p;
    }

    public FileDiff? Get(string path) => _byPath.GetValueOrDefault(Normalize(path));

    public bool IsCommentable(string path, int newLine) =>
        Get(path)?.Hunks.Any(h => h.Lines.Any(l => l.NewLine == newLine)) ?? false;

    public IEnumerable<int> CommentableLines(string path) =>
        Get(path)?.Hunks.SelectMany(h => h.Lines).Where(l => l.NewLine is not null).Select(l => l.NewLine!.Value) ?? [];

    public IReadOnlyList<int> AddedLines(string path) =>
        Get(path)?.Hunks.SelectMany(h => h.Lines).Where(l => l.Kind == LineKind.Added).Select(l => l.NewLine!.Value).ToList() ?? [];

    public IReadOnlyList<int> TouchedNewLines(string path)
    {
        var f = Get(path);
        if (f is null) return [];
        var set = new SortedSet<int>();
        foreach (var h in f.Hunks)
        {
            for (var k = 0; k < h.Lines.Count; k++)
            {
                var l = h.Lines[k];
                if (l.Kind == LineKind.Added) set.Add(l.NewLine!.Value);
                else if (l.Kind == LineKind.Deleted)
                {
                    var anchor = h.Lines.Skip(k + 1).FirstOrDefault(x => x.NewLine is not null)?.NewLine
                        ?? h.Lines.Take(k).LastOrDefault(x => x.NewLine is not null)?.NewLine;
                    if (anchor is not null) set.Add(anchor.Value);
                }
            }
        }
        return [.. set];
    }
}

public sealed class DiffApplyException(string message) : InvalidOperationException(message);

public static class DiffApplier
{
    public static string Apply(FileDiff diff, string oldText)
    {
        ArgumentNullException.ThrowIfNull(diff);
        ArgumentNullException.ThrowIfNull(oldText);
        if (diff.IsBinary) throw new DiffApplyException("İkili dosya uygulanamaz");
        var (old, oldEndsNl) = SplitLines(oldText);
        var result = new List<string>();
        var pos = 0;
        foreach (var h in diff.Hunks)
        {
            var start = h.OldCount == 0 ? h.OldStart : h.OldStart - 1;
            if (start < pos || start > old.Count) throw new DiffApplyException($"Hunk konumu geçersiz: {h.OldStart}");
            result.AddRange(old.Skip(pos).Take(start - pos));
            pos = start;
            foreach (var l in h.Lines)
            {
                if (l.Kind != LineKind.Added)
                {
                    if (pos >= old.Count || old[pos] != l.Text)
                        throw new DiffApplyException($"Satır {pos + 1} beklenen içerikle uyuşmuyor");
                    pos++;
                }
                if (l.Kind != LineKind.Deleted) result.Add(l.Text);
            }
        }
        var reachedEnd = pos == old.Count && diff.Hunks.Count > 0;
        result.AddRange(old.Skip(pos));
        if (result.Count == 0) return "";
        var endsNl = oldEndsNl;
        if (reachedEnd)
        {
            var last = diff.Hunks[^1].Lines.LastOrDefault(l => l.Kind != LineKind.Deleted);
            endsNl = last is null ? oldEndsNl : !last.NoNewlineAtEnd;
        }
        var text = string.Join('\n', result);
        return endsNl ? text + "\n" : text;
    }

    internal static (List<string> Lines, bool EndsWithNewline) SplitLines(string text)
    {
        if (text.Length == 0) return ([], true);
        var parts = new List<string>(text.Split('\n'));
        var endsNl = text.EndsWith('\n');
        if (endsNl) parts.RemoveAt(parts.Count - 1);
        return (parts, endsNl);
    }
}
