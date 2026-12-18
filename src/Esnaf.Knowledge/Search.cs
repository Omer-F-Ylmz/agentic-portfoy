using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Esnaf.Knowledge;

public sealed record SearchHit(Chunk Chunk, double Score, int? Bm25Rank, int? VectorRank);

public static class TrText
{
    private static readonly CultureInfo Tr = new("tr-TR");
    private static readonly HashSet<string> Stop =
    [
        "ve", "veya", "ile", "bir", "bu", "şu", "o", "da", "de", "mi", "mı", "mu", "mü", "ne", "için", "gibi", "çok", "daha",
        "en", "her", "ama", "ya", "ki", "nasıl", "neden", "hangi", "kaç", "var", "yok", "mısınız", "misiniz", "musunuz", "müsünüz", "acaba"
    ];

    public static IEnumerable<string> Terms(string text)
    {
        var lower = text.ToLower(Tr);
        if (lower.Contains('-'))
            lower += " " + string.Join(' ', System.Text.RegularExpressions.Regex.Matches(lower, @"\w+(?:-\w+)+").Select(m => m.Value.Replace("-", "", StringComparison.Ordinal)));
        var sb = new StringBuilder();
        foreach (var c in lower.Append(' '))
        {
            if (char.IsLetterOrDigit(c)) { sb.Append(c); continue; }
            if (sb.Length > 0)
            {
                var w = sb.ToString();
                sb.Clear();
                if (w.Length < 2 || Stop.Contains(w)) continue;
                yield return Stem(w);
            }
        }
    }

    public static string Stem(string w) => w.Length > 5 && !w.All(char.IsDigit) ? w[..5] : w;
}

public sealed class Bm25Index
{
    private const double K1 = 1.2;
    private const double B = 0.75;
    private readonly List<(Chunk Chunk, Dictionary<string, int> Tf, int Length)> _docs = [];
    private readonly Dictionary<string, int> _df = [];
    private double _avgLength;

    public Bm25Index(IEnumerable<Chunk> chunks)
    {
        foreach (var c in chunks)
        {
            var terms = TrText.Terms(c.Heading + " " + c.Text).ToList();
            var tf = terms.GroupBy(t => t).ToDictionary(g => g.Key, g => g.Count());
            foreach (var t in tf.Keys) _df[t] = _df.GetValueOrDefault(t) + 1;
            _docs.Add((c, tf, terms.Count));
        }
        _avgLength = _docs.Count == 0 ? 0 : _docs.Average(d => d.Length);
    }

    public IReadOnlyList<(Chunk Chunk, double Score)> Search(string query, int k)
    {
        var q = TrText.Terms(query).Distinct().ToList();
        if (q.Count == 0 || _docs.Count == 0) return [];
        var n = _docs.Count;
        return _docs
            .Select(d => (d.Chunk, Score: q.Sum(t =>
            {
                if (!d.Tf.TryGetValue(t, out var f)) return 0;
                var df = _df[t];
                var idf = Math.Log(1 + (n - df + 0.5) / (df + 0.5));
                return idf * f * (K1 + 1) / (f + K1 * (1 - B + B * d.Length / _avgLength));
            })))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Chunk.Id, StringComparer.Ordinal)
            .Take(k)
            .ToList();
    }
}

public sealed class KnowledgeBase : IDisposable
{
    public const int RrfK = 60;
    public const int CandidatePool = 20;
    private readonly SqliteConnection _db;
    private readonly IEmbedder _embedder;
    private List<(Chunk Chunk, float[] Vector)> _items = [];
    private Bm25Index _bm25 = new([]);

    public KnowledgeBase(string connectionString, IEmbedder embedder)
    {
        _embedder = embedder;
        _db = new SqliteConnection(connectionString);
        _db.Open();
        using var cmd = _db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS chunks (
              id TEXT PRIMARY KEY, source TEXT NOT NULL, heading TEXT NOT NULL, text TEXT NOT NULL,
              suspicious INTEGER NOT NULL, dims INTEGER NOT NULL, vector BLOB NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_chunks_source ON chunks(source);
            """;
        cmd.ExecuteNonQuery();
        Reload();
    }

    public int Count => _items.Count;

    public IReadOnlyList<Chunk> Chunks => _items.Select(i => i.Chunk).ToList();

    public const int MaxChunksPerDocument = 1500;

    public int Ingest(SourceDocument doc)
    {
        var chunks = Chunker.Split(doc);
        if (chunks.Count > MaxChunksPerDocument) throw new InvalidDataException($"Belge çok uzun ({chunks.Count} parça, sınır {MaxChunksPerDocument}).");
        using var tx = _db.BeginTransaction();
        using (var del = _db.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM chunks WHERE source = $s";
            del.Parameters.AddWithValue("$s", doc.SourceId);
            del.ExecuteNonQuery();
        }
        foreach (var c in chunks)
        {
            var v = _embedder.Embed(EmbeddingText(c));
            using var ins = _db.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = "INSERT INTO chunks VALUES ($id, $src, $h, $t, $sus, $d, $v)";
            ins.Parameters.AddWithValue("$id", c.Id);
            ins.Parameters.AddWithValue("$src", c.SourceId);
            ins.Parameters.AddWithValue("$h", c.Heading);
            ins.Parameters.AddWithValue("$t", c.Text);
            ins.Parameters.AddWithValue("$sus", c.Suspicious ? 1 : 0);
            ins.Parameters.AddWithValue("$d", v.Length);
            ins.Parameters.AddWithValue("$v", MemoryMarshal.AsBytes(v.AsSpan()).ToArray());
            ins.ExecuteNonQuery();
        }
        tx.Commit();
        Reload();
        return chunks.Count;
    }

    public int IngestDirectory(string directory)
    {
        var total = 0;
        foreach (var f in Directory.EnumerateFiles(directory).Where(f => DocumentLoader.Extensions.Contains(Path.GetExtension(f).ToLowerInvariant())).Order(StringComparer.Ordinal))
            total += Ingest(DocumentLoader.Load(f));
        return total;
    }

    public void Remove(string sourceId)
    {
        using var del = _db.CreateCommand();
        del.CommandText = "DELETE FROM chunks WHERE source = $s";
        del.Parameters.AddWithValue("$s", sourceId);
        del.ExecuteNonQuery();
        Reload();
    }

    public IReadOnlyList<SearchHit> Search(string query, int k = 5, SearchMode mode = SearchMode.Hybrid)
    {
        if (string.IsNullOrWhiteSpace(query) || _items.Count == 0) return [];
        k = Math.Clamp(k, 1, 20);
        var lexical = mode == SearchMode.Vector ? [] : _bm25.Search(query, CandidatePool);
        var semantic = mode == SearchMode.Lexical ? [] : VectorSearch(query, CandidatePool);
        var scores = new Dictionary<string, (Chunk Chunk, double Score, int? Bm, int? Vec)>();
        for (var i = 0; i < lexical.Count; i++)
        {
            var c = lexical[i].Chunk;
            var cur = scores.GetValueOrDefault(c.Id, (c, 0, null, null));
            scores[c.Id] = (c, cur.Score + 1.0 / (RrfK + i + 1), i + 1, cur.Vec);
        }
        for (var i = 0; i < semantic.Count; i++)
        {
            var c = semantic[i].Chunk;
            var cur = scores.GetValueOrDefault(c.Id, (c, 0, null, null));
            scores[c.Id] = (c, cur.Score + 1.0 / (RrfK + i + 1), cur.Bm, i + 1);
        }
        return scores.Values
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Chunk.Id, StringComparer.Ordinal)
            .Take(k)
            .Select(x => new SearchHit(x.Chunk, x.Score, x.Bm, x.Vec))
            .ToList();
    }

    private List<(Chunk Chunk, float Score)> VectorSearch(string query, int k)
    {
        var q = _embedder.Embed(query);
        return _items
            .Select(i => (i.Chunk, Score: VectorMath.Dot(q, i.Vector)))
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Chunk.Id, StringComparer.Ordinal)
            .Take(k)
            .ToList();
    }

    private static string EmbeddingText(Chunk c) => c.Heading.Length > 0 ? $"{c.Heading}: {c.Text}" : c.Text;

    private void Reload()
    {
        var items = new List<(Chunk, float[])>();
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT id, source, heading, text, suspicious, dims, vector FROM chunks ORDER BY id";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var bytes = (byte[])r[6];
            var v = MemoryMarshal.Cast<byte, float>(bytes).ToArray();
            if (v.Length != r.GetInt32(5) || v.Length != _embedder.Dimensions) continue;
            items.Add((new Chunk(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4) == 1), v));
        }
        _items = items;
        _bm25 = new Bm25Index(items.Select(i => i.Item1));
    }

    public void Dispose() => _db.Dispose();
}

public enum SearchMode
{
    Hybrid,
    Lexical,
    Vector
}
