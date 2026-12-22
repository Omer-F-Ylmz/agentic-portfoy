using Microsoft.Extensions.AI;

namespace Nobetci.Eval;

/// <summary>Prints what each provider did with a call: how it ended, how long it wrote, or why it failed. On with --trace.</summary>
internal sealed class TraceChat(string provider, IChatClient inner) : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        try
        {
            var r = await base.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
            var tools = r.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Count();
            Console.WriteLine($"  ~ {provider}: {r.FinishReason}, {r.Usage?.OutputTokenCount} token, {r.Text.Length} harf, {tools} araç");
            return r;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            Console.WriteLine($"  ~ {provider}: {ex.GetType().Name} {(ex.Message.Length > 90 ? ex.Message[..90] : ex.Message).ReplaceLineEndings(" ")}");
            throw;
        }
    }
}
