using System.ClientModel;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using OpenAI;

namespace Omer.AgentKit;

public sealed record LlmProvider(string Name, Uri Endpoint, string ApiKeyEnv, string Model, bool SupportsToolCalls = true, bool SupportsSampling = true)
{
    public string? ApiKey => Environment.GetEnvironmentVariable(ApiKeyEnv)
        ?? Environment.GetEnvironmentVariable(ApiKeyEnv, EnvironmentVariableTarget.User);

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey);

    public IChatClient CreateClient() =>
        new OpenAIClient(new ApiKeyCredential(ApiKey ?? throw new InvalidOperationException($"{ApiKeyEnv} tanımlı değil")),
                new OpenAIClientOptions
                {
                    Endpoint = Endpoint,
                    NetworkTimeout = TimeSpan.FromSeconds(45),
                    RetryPolicy = new System.ClientModel.Primitives.ClientRetryPolicy(maxRetries: 0)
                })
            .GetChatClient(Model)
            .AsIChatClient();
}

public static class Providers
{
    public static LlmProvider Groq(string? model = null) => new(
        "groq",
        new Uri("https://api.groq.com/openai/v1"),
        "GROQ_API_KEY",
        model ?? Env("AGENTKIT_GROQ_MODEL", "openai/gpt-oss-120b"));

    public static LlmProvider Gemini(string? model = null) => new(
        "gemini",
        new Uri("https://generativelanguage.googleapis.com/v1beta/openai/"),
        "GEMINI_API_KEY",
        model ?? Env("AGENTKIT_GEMINI_MODEL", "gemini-flash-lite-latest"),
        SupportsToolCalls: false);

    public static LlmProvider OpenRouter(string? model = null) => new(
        "openrouter",
        new Uri("https://openrouter.ai/api/v1"),
        "OPENROUTER_API_KEY",
        model ?? Env("AGENTKIT_OPENROUTER_MODEL", "~z-ai/glm-latest:free"));

    public static LlmProvider GroqSmall(string? model = null) => new(
        "groq-small",
        new Uri("https://api.groq.com/openai/v1"),
        "GROQ_API_KEY",
        model ?? Env("AGENTKIT_GROQ_SMALL_MODEL", "openai/gpt-oss-20b"));

    public static LlmProvider Mistral(string? model = null) => new(
        "mistral",
        new Uri("https://api.mistral.ai/v1"),
        "MISTRAL_API_KEY",
        model ?? Env("AGENTKIT_MISTRAL_MODEL", "mistral-small-latest"));

    public static LlmProvider Nvidia(string? model = null) => new(
        "nvidia",
        new Uri("https://integrate.api.nvidia.com/v1"),
        "NVIDIA_API_KEY",
        model ?? Env("AGENTKIT_NVIDIA_MODEL", "nvidia/nemotron-3.5-super-vl-120b-a12b"));

    /// <summary>
    /// Claude through Anthropic's OpenAI-compatible endpoint. Paid (or promotional) API credit, so it is never in the default
    /// chain: it is used only when AGENTKIT_CHAIN names it.
    /// </summary>
    public static LlmProvider Claude(string? model = null) => new(
        "claude",
        new Uri("https://api.anthropic.com/v1/"),
        "ANTHROPIC_API_KEY",
        model ?? Env("AGENTKIT_CLAUDE_MODEL", "claude-sonnet-5-5"),
        SupportsSampling: false);

    public static IReadOnlyList<LlmProvider> Free() => [Groq(), Mistral(), Nvidia(), GroqSmall(), Gemini(), OpenRouter()];

    /// <summary>The free chain, or the comma-separated provider names in AGENTKIT_CHAIN (for example "claude,groq").</summary>
    public static IReadOnlyList<LlmProvider> DefaultChain() => Chain(Environment.GetEnvironmentVariable("AGENTKIT_CHAIN"));

    public static IReadOnlyList<LlmProvider> Chain(string? names)
    {
        if (string.IsNullOrWhiteSpace(names)) return Free();
        var all = Free().Append(Claude()).ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        return [.. names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(n => all.TryGetValue(n, out var p) ? p : null).OfType<LlmProvider>()];
    }

    private static string Env(string name, string fallback) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : fallback;
}

public sealed class LlmRouter : IChatClient
{
    private readonly IReadOnlyList<(LlmProvider Provider, IChatClient Client)> _chain;
    private readonly Dictionary<string, DateTimeOffset> _cooldownUntil = new();
    private readonly TimeSpan _cooldown;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private readonly TimeSpan? _patience;
    private readonly Action<string, Exception>? _failed;

    public LlmRouter(IEnumerable<LlmProvider> providers, TimeSpan? cooldown = null, TimeProvider? time = null, TimeSpan? patience = null, Action<string, Exception>? failed = null)
        : this(providers.Where(p => p.IsConfigured).Select(p => (p, p.CreateClient())), cooldown, time, patience, failed)
    {
    }

    /// <param name="chain">Asked in this order.</param>
    /// <param name="cooldown">How long a provider that failed goes to the end of the line.</param>
    /// <param name="time">Clock, for tests.</param>
    /// <param name="patience">How long one provider may think while somebody waits for the answer; after that the next one is asked.</param>
    /// <param name="failed">Told about every provider that failed, so that the owner can see it in a log.</param>
    public LlmRouter(IEnumerable<(LlmProvider Provider, IChatClient Client)> chain, TimeSpan? cooldown = null, TimeProvider? time = null, TimeSpan? patience = null, Action<string, Exception>? failed = null)
    {
        _patience = patience;
        _failed = failed;
        _chain = chain.ToList();
        if (_chain.Count == 0) throw new InvalidOperationException("Yapılandırılmış LLM sağlayıcısı yok");
        _cooldown = cooldown ?? TimeSpan.FromSeconds(60);
        _time = time ?? TimeProvider.System;
    }

    public string? LastProvider { get; private set; }

    /// <summary>Newer Claude models reject sampling parameters; they are dropped for providers that do not take them.</summary>
    public static ChatOptions? For(LlmProvider provider, ChatOptions? options)
    {
        if (options is null || provider.SupportsSampling) return options;
        var copy = options.Clone();
        copy.Temperature = null;
        copy.TopP = null;
        copy.TopK = null;
        return copy;
    }

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = messages as IList<ChatMessage> ?? messages.ToList();
        var errors = new List<Exception>();
        (string Provider, ChatResponse Response)? empty = null;
        UsageDetails? wasted = null;
        foreach (var (provider, client) in Candidates(options))
        {
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            using var clock = _patience is { } p ? new CancellationTokenSource(p, _time) : null;
            using var link = clock?.Token.Register(attempt.Cancel);
            try
            {
                var response = await client.GetResponseAsync(list, For(provider, options), attempt.Token).ConfigureAwait(false);
                if (IsEmpty(response, list))
                {
                    empty = (provider.Name, response);
                    if (response.Usage is { } lost) (wasted ??= new UsageDetails()).Add(lost);
                    continue;
                }
                return Answer(provider.Name, response);
            }
            catch (Exception ex) when (IsRetryable(ex, cancellationToken))
            {
                MarkFailed(provider);
                _failed?.Invoke(provider.Name, ex);
                errors.Add(new LlmProviderException(provider.Name, ex));
            }
        }
        if (empty is { } last)
        {
            last.Response.Usage = null;
            return Answer(last.Provider, last.Response);
        }
        throw new AggregateException("Bütün LLM sağlayıcıları başarısız", errors);

        ChatResponse Answer(string provider, ChatResponse response)
        {
            LastProvider = provider;
            if (wasted is not null)
            {
                if (response.Usage is { } used) wasted.Add(used);
                response.Usage = wasted;
            }
            response.AdditionalProperties ??= new();
            response.AdditionalProperties["agentkit.provider"] = provider;
            return response;
        }
    }

    /// <summary>
    /// Reasoning models can spend the whole output limit thinking and return nothing. That is no answer, so the next provider is
    /// asked. An empty message right after a tool result is different: the model has done its work and has nothing to add.
    /// </summary>
    private static bool IsEmpty(ChatResponse response, IList<ChatMessage> messages) =>
        string.IsNullOrWhiteSpace(response.Text)
        && !response.Messages.SelectMany(m => m.Contents).Any(c => c is FunctionCallContent)
        && (response.FinishReason == ChatFinishReason.Length || messages.Count == 0 || messages[^1].Role != ChatRole.Tool);

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var list = messages as IList<ChatMessage> ?? messages.ToList();
        var errors = new List<Exception>();
        foreach (var (provider, client) in Candidates(options))
        {
            var enumerator = client.GetStreamingResponseAsync(list, For(provider, options), cancellationToken).GetAsyncEnumerator(cancellationToken);
            bool hasFirst;
            try
            {
                hasFirst = await enumerator.MoveNextAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (IsRetryable(ex, cancellationToken))
            {
                await enumerator.DisposeAsync().ConfigureAwait(false);
                MarkFailed(provider);
                errors.Add(new LlmProviderException(provider.Name, ex));
                continue;
            }

            LastProvider = provider.Name;
            await using (enumerator.ConfigureAwait(false))
            {
                if (!hasFirst) yield break;
                yield return enumerator.Current;
                while (await enumerator.MoveNextAsync().ConfigureAwait(false))
                    yield return enumerator.Current;
            }
            yield break;
        }
        throw new AggregateException("Bütün LLM sağlayıcıları başarısız", errors);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceType.IsInstanceOfType(this) ? this : _chain[0].Client.GetService(serviceType, serviceKey);

    public void Dispose()
    {
        foreach (var (_, client) in _chain) client.Dispose();
    }

    private IEnumerable<(LlmProvider Provider, IChatClient Client)> Candidates(ChatOptions? options)
    {
        var needsTools = options?.Tools is { Count: > 0 };
        var eligible = needsTools ? _chain.Where(c => c.Provider.SupportsToolCalls).ToList() : _chain.ToList();
        if (eligible.Count == 0) throw new InvalidOperationException("Araç çağrısını destekleyen yapılandırılmış LLM sağlayıcısı yok");
        var now = _time.GetUtcNow();
        List<(LlmProvider, IChatClient)> ready, cooling;
        lock (_gate)
        {
            ready = eligible.Where(c => !_cooldownUntil.TryGetValue(c.Provider.Name, out var until) || until <= now).ToList();
            cooling = eligible.Except(ready).ToList();
        }
        return ready.Concat(cooling);
    }

    private void MarkFailed(LlmProvider provider)
    {
        lock (_gate) _cooldownUntil[provider.Name] = _time.GetUtcNow() + _cooldown;
    }

    private static bool IsRetryable(Exception ex, CancellationToken ct) =>
        !ct.IsCancellationRequested && ex is not BudgetExhaustedException && ex is not ArgumentException;
}

public sealed class LlmProviderException(string provider, Exception inner)
    : Exception($"{provider}: {inner.Message}", inner)
{
    public string Provider { get; } = provider;
}

public sealed class BudgetExhaustedException(long used, long limit)
    : Exception($"budget_exhausted: {used}/{limit} token")
{
    public long Used { get; } = used;
    public long Limit { get; } = limit;
}

public sealed class TokenBudget(long maxTokens)
{
    private long _used;

    public long MaxTokens { get; } = maxTokens;
    public long Used => Interlocked.Read(ref _used);
    public long Remaining => Math.Max(0, MaxTokens - Used);
    public bool IsExhausted => Used >= MaxTokens;

    public void Add(UsageDetails? usage)
    {
        if (usage is null) return;
        var total = usage.TotalTokenCount ?? (usage.InputTokenCount ?? 0) + (usage.OutputTokenCount ?? 0);
        Add(total);
    }

    /// <summary>Counts tokens. The number comes from the provider, so a negative value never gives budget back.</summary>
    public void Add(long tokens)
    {
        if (tokens > 0) Interlocked.Add(ref _used, tokens);
    }

    /// <summary>Rough count (four characters a token) for providers that report no usage; without it a budget would never run out.</summary>
    public static long Estimate(IEnumerable<ChatMessage> messages) =>
        messages.Sum(m => m.Contents.Sum(c => c switch
        {
            TextContent t => (long)(t.Text?.Length ?? 0),
            FunctionCallContent f => 40 + (f.Arguments?.Sum(a => (a.Value?.ToString()?.Length ?? 0) + a.Key.Length) ?? 0),
            FunctionResultContent r => r.Result?.ToString()?.Length ?? 0,
            _ => 0L,
        })) / 4 + 1;

    public void EnsureAvailable()
    {
        if (IsExhausted) throw new BudgetExhaustedException(Used, MaxTokens);
    }
}

public sealed class BudgetChatClient(IChatClient inner, TokenBudget budget) : DelegatingChatClient(inner)
{
    public TokenBudget Budget { get; } = budget;

    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Budget.EnsureAvailable();
        var list = messages as IList<ChatMessage> ?? messages.ToList();
        var response = await base.GetResponseAsync(list, options, cancellationToken).ConfigureAwait(false);
        if (IsReported(response.Usage)) Budget.Add(response.Usage);
        else Budget.Add(TokenBudget.Estimate(list) + TokenBudget.Estimate(response.Messages));
        return response;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Budget.EnsureAvailable();
        var list = messages as IList<ChatMessage> ?? messages.ToList();
        var reported = false;
        long characters = 0;
        try
        {
            await foreach (var update in base.GetStreamingResponseAsync(list, options, cancellationToken).ConfigureAwait(false))
            {
                foreach (var usage in update.Contents.OfType<UsageContent>())
                {
                    if (!IsReported(usage.Details)) continue;
                    reported = true;
                    Budget.Add(usage.Details);
                }
                characters += update.Text?.Length ?? 0;
                yield return update;
            }
        }
        finally
        {
            if (!reported) Budget.Add(TokenBudget.Estimate(list) + characters / 4);
        }
    }

    private static bool IsReported(UsageDetails? u) => u is not null && ((u.TotalTokenCount ?? 0) > 0 || (u.InputTokenCount ?? 0) > 0 || (u.OutputTokenCount ?? 0) > 0);
}
