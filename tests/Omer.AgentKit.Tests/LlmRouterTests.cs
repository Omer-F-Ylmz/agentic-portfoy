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
        var a = new FakeClient(fail: true);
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

    private sealed class FakeClient(bool fail = false, string text = "", long tokens = 0) : IChatClient
    {
        public bool Fail { get; set; } = fail;
        public int Calls { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            if (Fail) throw new HttpRequestException("429");
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text))
            {
                Usage = new UsageDetails { TotalTokenCount = tokens }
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
