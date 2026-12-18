using System.Text.Json;
using Esnaf.Knowledge;
using Xunit.Abstractions;

namespace Esnaf.Tests;

public sealed class ModelFixture : IDisposable
{
    public OnnxEmbedder Embedder { get; }

    public ModelFixture()
    {
        var dir = ModelStore.EnsureAsync().GetAwaiter().GetResult();
        Embedder = new OnnxEmbedder(dir);
    }

    public void Dispose() => Embedder.Dispose();
}

[Trait("Category", "Model")]
public class ModelTests(ModelFixture model, ITestOutputHelper output) : IClassFixture<ModelFixture>
{
    private sealed record Reference(JsonElement Samples);

    [Fact]
    public void Tokenizer_and_vectors_match_python_reference()
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "embedding-reference.json")));
        foreach (var s in json.RootElement.GetProperty("samples").EnumerateArray())
        {
            var text = s.GetProperty("text").GetString()!;
            var ids = s.GetProperty("ids").EnumerateArray().Select(x => x.GetInt32()).ToList();
            Assert.Equal(ids, model.Embedder.Tokenize(text));
            var expected = s.GetProperty("vector").EnumerateArray().Select(x => x.GetSingle()).ToArray();
            var actual = model.Embedder.Embed(text);
            Assert.Equal(384, actual.Length);
            Assert.True(VectorMath.Dot(expected, actual) > 0.9999f, text);
        }
    }

    [Fact]
    public void Paraphrases_are_closer_than_unrelated()
    {
        var a = model.Embedder.Embed("Randevumu iptal etmek istiyorum");
        var b = model.Embedder.Embed("Rezervasyonumu nasıl iptal ederim?");
        var c = model.Embedder.Embed("Otopark ücretsiz mi?");
        Assert.True(VectorMath.Dot(a, b) > VectorMath.Dot(a, c) + 0.2f);
    }

    [Fact]
    public void Batch_equals_single_and_long_text_is_truncated()
    {
        var texts = new[] { "kısa", string.Join(' ', Enumerable.Repeat("uzun cümle tekrarı", 300)) };
        var batch = model.Embedder.EmbedBatch(texts);
        for (var i = 0; i < texts.Length; i++)
            Assert.Equal(model.Embedder.Embed(texts[i]), batch[i]);
        Assert.Equal(OnnxEmbedder.MaxTokens, model.Embedder.Tokenize(texts[1]).Count);
        Assert.Equal(2, model.Embedder.Tokenize(texts[1])[^1]);
    }

    [Fact]
    public void Hybrid_recall_at_5_meets_target()
    {
        using var kb = new KnowledgeBase($"Data Source=file:kb-{Guid.NewGuid():N}?mode=memory&cache=shared", model.Embedder);
        kb.IngestDirectory(KnowledgeBaseTests.SamplesDir());
        var questions = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "retrieval-questions.jsonl"))
            .Where(l => l.Trim().Length > 0)
            .Select(l => JsonDocument.Parse(l).RootElement)
            .Select(e => (Q: e.GetProperty("q").GetString()!, Expect: e.GetProperty("expect").EnumerateArray().Select(x => x.GetString()!).ToList()))
            .ToList();
        Assert.Equal(30, questions.Count);
        var known = kb.Chunks.Select(c => c.Id).ToHashSet();
        Assert.All(questions.SelectMany(q => q.Expect), id => Assert.Contains(known, k => k == id || k.StartsWith(id + "-")));

        double Recall(SearchMode mode, int k, List<string> misses)
        {
            var hit = 0;
            foreach (var (q, expect) in questions)
            {
                var ids = kb.Search(q, k, mode).Select(h => h.Chunk.Id).ToList();
                if (ids.Any(id => expect.Any(e => id == e || id.StartsWith(e + "-")))) hit++;
                else misses.Add($"{mode}: {q} -> {string.Join(", ", ids.Take(3))}");
            }
            return (double)hit / questions.Count;
        }

        var misses = new List<string>();
        var lexical5 = Recall(SearchMode.Lexical, 5, misses);
        var vector5 = Recall(SearchMode.Vector, 5, misses);
        var hybrid5 = Recall(SearchMode.Hybrid, 5, misses);
        var hybrid1 = Recall(SearchMode.Hybrid, 1, []);
        output.WriteLine($"recall@5 lexical={lexical5:P0} vector={vector5:P0} hybrid={hybrid5:P0}; hybrid recall@1={hybrid1:P0}; chunks={kb.Count}");
        foreach (var m in misses) output.WriteLine(m);
        Assert.True(hybrid5 >= 0.9, $"hybrid recall@5 {hybrid5:P0}");
    }
}
