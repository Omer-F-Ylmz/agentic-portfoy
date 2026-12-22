using System.Text.Json;
using Microsoft.Extensions.AI;
using PrReview.Agent;
using PrReview.Cli;
using PrReview.Core;

namespace PrReview.Tests;

/// <summary>The demo page plays these recordings; its numbers have to stay what the page says.</summary>
public class RecordedTests
{
    public static TheoryData<string> Changes => [.. Directory.EnumerateDirectories(Path.Combine(Bench.Root, "bench", "prs")).Select(d => Path.GetFileName(d)).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task A_recorded_answer_goes_through_the_same_checks(string id)
    {
        var folder = Path.Combine(Bench.Root, "bench", "prs", id);
        var expected = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "expected.json"))).RootElement;
        var recording = Path.Combine(folder, "recording.json");
        using IChatClient model = File.Exists(recording) ? new RecordedModel(JsonSerializer.Deserialize<Recording>(File.ReadAllText(recording), Recording.Json)!) : new OfflineReviewClient();
        var change = ChangeSet.FromPatch(Bench.Root, Bench.Patch(id), expected.GetProperty("title").GetString());
        var r = await new ReviewPipeline(model, new PipelineOptions(AnalyzerMode.InProcess, SourceScope: "bench")).RunAsync(change);
        Assert.Null(r.Review.Error);
        foreach (var bug in expected.GetProperty("bugs").EnumerateArray())
            Assert.Contains(r.Review.Kept, f => f.Path == bug.GetProperty("file").GetString() && Math.Abs(f.Line - bug.GetProperty("line").GetInt32()) <= 3);
        // C03 is the one false alarm of this model, and the page shows it as such.
        if (!expected.GetProperty("seeded").GetBoolean()) Assert.Equal(id == "C03" ? 1 : 0, r.Review.Kept.Count);
    }

    [Fact]
    public async Task What_is_recorded_can_be_said_again()
    {
        using var recorder = new RecordingChatClient(new ScriptedChatClient().Call("read_lines", new() { ["path"] = "a.cs", ["from"] = 1 }).Say("Bitti."));
        for (var i = 0; i < 2; i++) await recorder.GetResponseAsync([new ChatMessage(ChatRole.User, "oku")]);
        var text = JsonSerializer.Serialize(new Recording("model", "2026-12-22", recorder.Turns), Recording.Json);
        using var again = new RecordedModel(JsonSerializer.Deserialize<Recording>(text, Recording.Json)!);
        var call = Assert.IsType<FunctionCallContent>((await again.GetResponseAsync([])).Messages.Single().Contents.Single());
        Assert.Equal(("read_lines", "a.cs"), (call.Name, call.Arguments!["path"]!.ToString()));
        Assert.Equal("Bitti.", (await again.GetResponseAsync([])).Text);
        Assert.Equal("", (await again.GetResponseAsync([])).Text);
    }
}
