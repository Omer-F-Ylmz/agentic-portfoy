using Omer.AgentKit;

namespace Omer.AgentKit.Tests;

public class ChainTests
{
    [Fact]
    public void Default_chain_is_free_only()
    {
        var names = Providers.Chain(null).Select(p => p.Name).ToList();
        Assert.Equal(["groq", "mistral", "nvidia", "groq-small", "gemini", "openrouter"], names);
        Assert.DoesNotContain("claude", names);
    }

    [Fact]
    public void Chain_follows_the_listed_order_and_drops_unknown_names()
    {
        var chain = Providers.Chain(" claude , groq,yok ,GEMINI");
        Assert.Equal(["claude", "groq", "gemini"], chain.Select(p => p.Name));
        Assert.Equal("ANTHROPIC_API_KEY", chain[0].ApiKeyEnv);
        Assert.Equal(new Uri("https://api.anthropic.com/v1/"), chain[0].Endpoint);
    }

    [Fact]
    public void Sampling_options_are_dropped_only_for_providers_that_reject_them()
    {
        var options = new Microsoft.Extensions.AI.ChatOptions { Temperature = 0.4f, TopP = 0.9f, MaxOutputTokens = 300 };
        var forClaude = LlmRouter.For(Providers.Claude(), options)!;
        Assert.Null(forClaude.Temperature);
        Assert.Null(forClaude.TopP);
        Assert.Equal(300, forClaude.MaxOutputTokens);
        Assert.Equal(0.4f, options.Temperature);
        Assert.Same(options, LlmRouter.For(Providers.Groq(), options));
    }
}
