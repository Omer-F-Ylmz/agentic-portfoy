using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using Omer.AgentKit;

namespace Omer.AgentKit.Tests;

public class LlmRouterTests
{
    private static LlmProvider P(string name, bool tools = true) => new(name, new Uri("https://example.invalid"), "X", "m", tools);

    private static readonly ChatOptions WithTool = new() { Tools = [AIFunctionFactory.Create(() => "x", "t")] };

    [Fact]
    public async Task Tool_requests_skip_providers_without_tool_support()
    {
        var noTools = new FakeClient(text: "gemini");
        using var router = new LlmRouter([(P("gemini", tools: false), noTools), (P("groq"), new FakeClient(text: "groq"))]);
        var r = await router.GetResponseAsync("x", WithTool);
        Assert.Equal("groq", r.Text);
        Assert.Equal(0, noTools.Calls);
    }

    [Fact]
    public async Task Plain_requests_still_use_providers_without_tool_support()
    {
        using var router = new LlmRouter([(P("gemini", tools: false), new FakeClient(text: "gemini")), (P("groq"), new FakeClient(text: "groq"))]);
        Assert.Equal("gemini", (await router.GetResponseAsync("x")).Text);
    }

    [Fact]
    public async Task Tool_request_without_capable_provider_fails_clearly()
    {
        using var router = new LlmRouter([(P("gemini", tools: false), new FakeClient(text: "g"))]);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => router.GetResponseAsync("x", WithTool));
        Assert.Contains("Araç", ex.Message);
    }

    /// <summary>Answers only when the clock has run past the caller's patience.</summary>
    private sealed class SlowClient(FakeTimeProvider clock, TimeSpan takes) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            clock.Advance(takes);
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "yavaş")));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }

    [Theory]
    [InlineData(14, "yavaş")]
    [InlineData(15, "hızlı")]
    public async Task A_provider_that_keeps_a_person_waiting_loses_its_turn(int seconds, string expected)
    {
        var clock = new FakeTimeProvider();
        var failed = new List<string>();
        using var router = new LlmRouter([(P("a"), new SlowClient(clock, TimeSpan.FromSeconds(seconds))), (P("b"), new FakeClient(text: "hızlı"))], time: clock,
            patience: TimeSpan.FromSeconds(15), failed: (name, _) => failed.Add(name));
        Assert.Equal(expected, (await router.GetResponseAsync("x")).Text);
        Assert.Equal(expected == "hızlı" ? ["a"] : [], failed);
    }

    [Fact]
    public async Task Falls_back_to_next_provider_on_error()
    {
        using var router = new LlmRouter([(P("a"), new FakeClient(fail: true)), (P("b"), new FakeClient(text: "ok", tokens: 10))]);
        var r = await router.GetResponseAsync("hi");
        Assert.Equal("ok", r.Text);
        Assert.Equal("b", router.LastProvider);
    }

    [Fact]
    public async Task Failed_provider_is_skipped_during_cooldown_then_retried()
    {
        var time = new FakeTimeProvider();
        var a = new FakeClient(fail: true, text: "geri geldi");
        var b = new FakeClient(text: "ok");
        using var router = new LlmRouter([(P("a"), a), (P("b"), b)], TimeSpan.FromSeconds(60), time);

        await router.GetResponseAsync("1");
        a.Fail = false;
        await router.GetResponseAsync("2");
        Assert.Equal("b", router.LastProvider);
        Assert.Equal(1, a.Calls);

        time.Advance(TimeSpan.FromSeconds(61));
        await router.GetResponseAsync("3");
        Assert.Equal("a", router.LastProvider);
    }

    [Fact]
    public async Task Throws_aggregate_when_all_fail()
    {
        using var router = new LlmRouter([(P("a"), new FakeClient(fail: true)), (P("b"), new FakeClient(fail: true))]);
        var ex = await Assert.ThrowsAsync<AggregateException>(() => router.GetResponseAsync("x"));
        Assert.Equal(2, ex.InnerExceptions.Count);
    }

    [Fact]
    public async Task Streaming_falls_back_before_first_update()
    {
        using var router = new LlmRouter([(P("a"), new FakeClient(fail: true)), (P("b"), new FakeClient(text: "akış"))]);
        var text = "";
        await foreach (var u in router.GetStreamingResponseAsync("x")) text += u.Text;
        Assert.Equal("akış", text);
        Assert.Equal("b", router.LastProvider);
    }

    [Fact]
    public async Task Budget_blocks_after_limit()
    {
        var budget = new TokenBudget(15);
        using var client = new BudgetChatClient(new FakeClient(text: "ok", tokens: 10), budget);
        await client.GetResponseAsync("1");
        await client.GetResponseAsync("2");
        Assert.True(budget.IsExhausted);
        var ex = await Assert.ThrowsAsync<BudgetExhaustedException>(() => client.GetResponseAsync("3"));
        Assert.Equal(20, ex.Used);
    }

    [Fact]
    public async Task Budget_exception_is_not_swallowed_by_router()
    {
        using var router = new LlmRouter([(P("a"), new ThrowingBudget()), (P("b"), new FakeClient(text: "ok"))]);
        await Assert.ThrowsAsync<BudgetExhaustedException>(() => router.GetResponseAsync("x"));
    }

    [Fact]
    public async Task An_empty_answer_goes_to_the_next_provider_and_still_costs()
    {
        var thinker = new FakeClient(text: "", tokens: 600);
        using var router = new LlmRouter([(P("a"), thinker), (P("b"), new FakeClient(text: "ok", tokens: 40))]);
        var r = await router.GetResponseAsync("x");
        Assert.Equal(("ok", "b", 640L), (r.Text, router.LastProvider, r.Usage!.TotalTokenCount));
        await router.GetResponseAsync("y");
        Assert.Equal(2, thinker.Calls);
    }

    [Fact]
    public async Task When_every_answer_is_empty_the_last_one_comes_back()
    {
        using var router = new LlmRouter([(P("a"), new FakeClient(text: " ", tokens: 600)), (P("b"), new FakeClient(fail: true)), (P("c"), new FakeClient(text: "", tokens: 300))]);
        var r = await router.GetResponseAsync("x");
        Assert.Equal(("", "c", 900L), (r.Text, router.LastProvider, r.Usage!.TotalTokenCount));
    }

    [Fact]
    public async Task Silence_after_a_tool_result_is_an_answer()
    {
        var next = new FakeClient(text: "ok");
        using var router = new LlmRouter([(P("a"), new FakeClient(text: "")), (P("b"), next)]);
        List<ChatMessage> done = [new(ChatRole.User, "x"), new(ChatRole.Assistant, [new FunctionCallContent("1", "t")]), new(ChatRole.Tool, [new FunctionResultContent("1", "bitti")])];
        Assert.Equal("", (await router.GetResponseAsync(done)).Text);
        Assert.Equal(0, next.Calls);
        // Cut off while thinking about the result is not the same as being done.
        using var cut = new LlmRouter([(P("a"), new FakeClient(text: "") { Finish = ChatFinishReason.Length }), (P("b"), next)]);
        Assert.Equal("ok", (await cut.GetResponseAsync(done)).Text);
    }

    private sealed class FakeClient(bool fail = false, string text = "", long tokens = 0) : IChatClient
    {
        public bool Fail { get; set; } = fail;
        public int Calls { get; private set; }
        public ChatFinishReason? Finish { get; init; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            if (Fail) throw new HttpRequestException("429");
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text))
            {
                Usage = new UsageDetails { TotalTokenCount = tokens },
                FinishReason = Finish,
            });
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Calls++;
            await Task.Yield();
            if (Fail) throw new HttpRequestException("503");
            yield return new ChatResponseUpdate(ChatRole.Assistant, text);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class ThrowingBudget : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new BudgetExhaustedException(10, 10);

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new BudgetExhaustedException(10, 10);

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}

public class BudgetAccountingTests
{
    private sealed class Reports(UsageDetails? usage, string text) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text)) { Usage = usage });

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant, text);
            if (usage is not null) yield return new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(usage)]);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }

    [Fact]
    public async Task Missing_usage_is_estimated_and_never_free()
    {
        var budget = new TokenBudget(100);
        using var client = new BudgetChatClient(new Reports(null, new string('c', 400)), budget);
        await client.GetResponseAsync(new string('q', 400));
        Assert.InRange(budget.Used, 200, 210);
        await Assert.ThrowsAsync<BudgetExhaustedException>(() => client.GetResponseAsync("daha"));
    }

    [Fact]
    public async Task Negative_usage_never_gives_budget_back()
    {
        var budget = new TokenBudget(1000);
        budget.Add(new UsageDetails { TotalTokenCount = 500 });
        using var client = new BudgetChatClient(new Reports(new UsageDetails { TotalTokenCount = -400 }, "ok"), budget);
        await client.GetResponseAsync("soru");
        Assert.True(budget.Used > 500);
    }

    [Fact]
    public async Task A_stream_without_usage_or_cut_short_is_counted()
    {
        var budget = new TokenBudget(10_000);
        using var client = new BudgetChatClient(new Reports(null, new string('c', 400)), budget);
        await foreach (var _ in client.GetStreamingResponseAsync(new string('q', 400))) break;
        Assert.InRange(budget.Used, 200, 210);
    }

    [Fact]
    public async Task Reported_stream_usage_is_counted_once()
    {
        var budget = new TokenBudget(10_000);
        using var client = new BudgetChatClient(new Reports(new UsageDetails { TotalTokenCount = 42 }, new string('c', 400)), budget);
        await foreach (var _ in client.GetStreamingResponseAsync("q")) { }
        Assert.Equal(42, budget.Used);
    }
}
