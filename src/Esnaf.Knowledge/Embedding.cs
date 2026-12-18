using System.Security.Cryptography;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Tokenizers;

namespace Esnaf.Knowledge;

public interface IEmbedder
{
    int Dimensions { get; }
    float[] Embed(string text);
}

public sealed class ModelIntegrityException(string message) : Exception(message);

public static class ModelStore
{
    public const string Revision = "e8f8c211226b894fcb81acc59f3b34ba3efd5f42";
    private const string BaseUrl = "https://huggingface.co/sentence-transformers/paraphrase-multilingual-MiniLM-L12-v2/resolve/" + Revision + "/";

    public static readonly IReadOnlyList<(string Local, string Remote, string Sha256)> Files =
    [
        ("model.onnx", "onnx/model_quint8_avx2.onnx", "98a01d88b7de996cdea58c32ca71208c09968d143798814b2ea09d3439dc334f"),
        ("tokenizer.json", "tokenizer.json", "2c3387be76557bd40970cec13153b3bbf80407865484b209e655e5e4729076b8"),
    ];

    public static string DefaultDirectory =>
        Environment.GetEnvironmentVariable("ESNAF_MODEL_DIR") is { Length: > 0 } d
            ? d
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "esnaf", "models", Revision[..8]);

    public static async Task<string> EnsureAsync(string? directory = null, HttpClient? http = null, CancellationToken ct = default)
    {
        directory ??= DefaultDirectory;
        Directory.CreateDirectory(directory);
        using var owned = http is null ? new HttpClient { Timeout = TimeSpan.FromMinutes(10) } : null;
        var client = http ?? owned!;
        foreach (var (local, remote, sha) in Files)
        {
            var path = Path.Combine(directory, local);
            if (File.Exists(path) && await HashAsync(path, ct) == sha) continue;
            var tmp = path + ".part";
            await using (var src = await client.GetStreamAsync(BaseUrl + remote, ct))
            await using (var dst = File.Create(tmp))
                await src.CopyToAsync(dst, ct);
            var actual = await HashAsync(tmp, ct);
            if (actual != sha)
            {
                File.Delete(tmp);
                throw new ModelIntegrityException($"{local} SHA256 uyuşmadı (beklenen {sha[..12]}…, gelen {actual[..12]}…).");
            }
            File.Move(tmp, path, overwrite: true);
        }
        return directory;
    }

    public static async Task<string> HashAsync(string path, CancellationToken ct = default)
    {
        await using var s = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(s, ct));
    }
}

public sealed class OnnxEmbedder : IEmbedder, IDisposable
{
    public const int MaxTokens = 128;
    private const int PadId = 1;
    private const int EosId = 2;
    private readonly InferenceSession _session;
    private readonly SentencePieceTokenizer _tokenizer;
    private readonly bool _needsTokenTypes;

    public OnnxEmbedder(string modelDirectory)
    {
        using var json = File.OpenRead(Path.Combine(modelDirectory, "tokenizer.json"));
        _tokenizer = SentencePieceTokenizer.CreateFromTokenizerJson(json, addBeginningOfSentence: true, addEndOfSentence: true);
        var options = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL, IntraOpNumThreads = Math.Min(4, Environment.ProcessorCount) };
        _session = new InferenceSession(Path.Combine(modelDirectory, "model.onnx"), options);
        _needsTokenTypes = _session.InputMetadata.ContainsKey("token_type_ids");
        Dimensions = _session.OutputMetadata.First().Value.Dimensions[^1];
    }

    public int Dimensions { get; }

    public IReadOnlyList<int> Tokenize(string text)
    {
        var ids = _tokenizer.EncodeToIds(text).ToList();
        if (ids.Count > MaxTokens)
        {
            ids.RemoveRange(MaxTokens - 1, ids.Count - (MaxTokens - 1));
            ids.Add(EosId);
        }
        return ids;
    }

    public float[] Embed(string text) => Run([text])[0];

    public IReadOnlyList<float[]> EmbedBatch(IReadOnlyList<string> texts) => texts.Select(Embed).ToList();

    private List<float[]> Run(IReadOnlyList<string> texts)
    {
        var tokenized = texts.Select(Tokenize).ToList();
        var len = tokenized.Max(t => t.Count);
        var ids = new DenseTensor<long>([texts.Count, len]);
        var mask = new DenseTensor<long>([texts.Count, len]);
        var types = new DenseTensor<long>([texts.Count, len]);
        for (var i = 0; i < tokenized.Count; i++)
            for (var j = 0; j < len; j++)
            {
                var real = j < tokenized[i].Count;
                ids[i, j] = real ? tokenized[i][j] : PadId;
                mask[i, j] = real ? 1 : 0;
            }
        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input_ids", ids),
            NamedOnnxValue.CreateFromTensor("attention_mask", mask)
        };
        if (_needsTokenTypes) inputs.Add(NamedOnnxValue.CreateFromTensor("token_type_ids", types));
        using var results = _session.Run(inputs);
        var hidden = results.First().AsTensor<float>();
        var dim = hidden.Dimensions[2];
        var output = new List<float[]>(texts.Count);
        for (var i = 0; i < tokenized.Count; i++)
        {
            var v = new float[dim];
            var n = tokenized[i].Count;
            for (var j = 0; j < n; j++)
                for (var k = 0; k < dim; k++)
                    v[k] += hidden[i, j, k];
            for (var k = 0; k < dim; k++) v[k] /= n;
            output.Add(VectorMath.Normalize(v));
        }
        return output;
    }

    public void Dispose() => _session.Dispose();
}

public static class VectorMath
{
    public static float[] Normalize(float[] v)
    {
        var norm = MathF.Sqrt(v.Sum(x => x * x));
        if (norm > 0) for (var i = 0; i < v.Length; i++) v[i] /= norm;
        return v;
    }

    public static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b) => System.Numerics.Tensors.TensorPrimitives.Dot(a, b);
}
