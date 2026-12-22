using System.Text.Json;
using Microsoft.Extensions.AI;

namespace PrReview.Agent;

/// <summary>One thing a model answered with: a sentence, or a tool it wanted called.</summary>
public sealed record RecordedPart(string? Text = null, string? Tool = null, IDictionary<string, object?>? Args = null);

/// <summary>What a real model answered in one review, turn by turn.</summary>
public sealed record Recording(string Model, string Date, IReadOnlyList<IReadOnlyList<RecordedPart>> Turns)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
}

/// <summary>Writes down every answer of the model behind it.</summary>
public sealed class RecordingChatClient(IChatClient inner) : DelegatingChatClient(inner)
{
    private readonly List<IReadOnlyList<RecordedPart>> _turns = [];

    public string? LastModel { get; private set; }

    public IReadOnlyList<IReadOnlyList<RecordedPart>> Turns => _turns;

    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var response = await base.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        LastModel = response.ModelId ?? LastModel;
        _turns.Add([.. response.Messages.SelectMany(m => m.Contents).Select(c => c switch
        {
            FunctionCallContent call => new RecordedPart(Tool: call.Name, Args: call.Arguments),
            TextContent { Text.Length: > 0 } text => new RecordedPart(text.Text),
            _ => null,
        }).OfType<RecordedPart>()]);
        return response;
    }
}

/// <summary>
/// Says again what a model said before. The tools it calls really run, and what it reports goes through the same checks, so a
/// replay shows the reviewer at work and only the model is on tape.
/// </summary>
public sealed class RecordedModel(Recording recording) : IChatClient
{
    private int _turn;

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var turn = _turn++;
        IReadOnlyList<RecordedPart> parts = turn < recording.Turns.Count ? recording.Turns[turn] : [new RecordedPart("")];
        List<AIContent> contents = [.. parts.Select((p, i) => p.Tool is { } tool ? (AIContent)new FunctionCallContent($"kayit-{turn}-{i}", tool, p.Args is null ? null : new Dictionary<string, object?>(p.Args)) : new TextContent(p.Text ?? ""))];
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, contents)) { ModelId = recording.Model });
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose() { }
}
