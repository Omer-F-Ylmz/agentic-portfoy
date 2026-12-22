using System.Diagnostics;
using Microsoft.Extensions.AI;

namespace Omer.AgentKit;

public sealed class AgentKitOptions
{
    public IEnumerable<LlmProvider>? Providers { get; init; }
    public long? MaxTokensPerRun { get; init; }
    public bool EnableTelemetry { get; init; } = true;
    public bool EnableSensitiveTelemetry { get; init; }
    public bool EnableFunctionInvocation { get; init; } = true;
    public int MaxToolIterations { get; init; } = 8;

    /// <summary>For a person who waits: how long one provider may take before the next one is asked.</summary>
    public TimeSpan? Patience { get; init; }

    public Action<string, Exception>? ProviderFailed { get; init; }
}

public sealed class AgentKitClient : IDisposable
{
    internal AgentKitClient(IChatClient chat, LlmRouter router, TokenBudget? budget)
    {
        Chat = chat;
        Router = router;
        Budget = budget;
    }

    public IChatClient Chat { get; }
    public LlmRouter Router { get; }
    public TokenBudget? Budget { get; }

    public void Dispose() => Chat.Dispose();
}

public static class AgentKit
{
    public const string TelemetrySource = "Omer.AgentKit";
    public static readonly ActivitySource Activity = new(TelemetrySource);

    public static AgentKitClient Create(AgentKitOptions? options = null)
    {
        options ??= new AgentKitOptions();
        var router = new LlmRouter(options.Providers ?? Omer.AgentKit.Providers.DefaultChain(), patience: options.Patience, failed: options.ProviderFailed);
        var budget = options.MaxTokensPerRun is { } max ? new TokenBudget(max) : null;

        var builder = new ChatClientBuilder(router);
        if (options.EnableFunctionInvocation)
            builder.UseFunctionInvocation(configure: f => f.MaximumIterationsPerRequest = options.MaxToolIterations);
        if (budget is not null)
            builder.Use(inner => new BudgetChatClient(inner, budget));
        if (options.EnableTelemetry)
            builder.UseOpenTelemetry(sourceName: TelemetrySource, configure: o => o.EnableSensitiveData = options.EnableSensitiveTelemetry);

        return new AgentKitClient(builder.Build(), router, budget);
    }

    public static IChatClient CreateChatClient(long? maxTokensPerRun = null, IEnumerable<LlmProvider>? providers = null) =>
        Create(new AgentKitOptions { MaxTokensPerRun = maxTokensPerRun, Providers = providers }).Chat;
}
