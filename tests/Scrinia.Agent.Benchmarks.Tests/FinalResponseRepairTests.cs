using Microsoft.Extensions.AI;

namespace Scrinia.Agent.Benchmarks.Tests;

public sealed class FinalResponseRepairTests
{
    private static FinalResponseRepair? Repair(ChatResponse response) =>
        string.IsNullOrWhiteSpace(response.Text) ? new("empty", "Return final JSON.") : null;

    [Fact]
    public async Task Repair_preserves_history_options_and_accounts_for_failed_response()
    {
        await using var events = new CapturingEvents();
        var fake = new ScriptedChatClient(
            ScriptedChatClient.Text("", new() { InputTokenCount = 10, OutputTokenCount = 2 }),
            ScriptedChatClient.Text("valid", new() { InputTokenCount = 12, OutputTokenCount = 3 }));
        using var observed = new ObservedChatClient(fake, ObservedChatClientTests.Settings,
            ObservedChatClientTests.Limits, events, "retrieve", getFinalResponseRepair: Repair);
        var options = new ChatOptions { Instructions = "original" };
        var result = await observed.GetResponseAsync([new(ChatRole.User, "question"),
            new(ChatRole.Tool, [new FunctionResultContent("call", "stored evidence")])], options);
        Assert.Equal("valid", result.Text);
        Assert.Equal(new UsageTotals(22, 5), observed.Usage);
        Assert.Equal(2, observed.ModelRequests);
        Assert.All(fake.Requests, r => {
            Assert.Equal(2, r.Messages.Length);
            Assert.Equal("stored evidence", Assert.IsType<FunctionResultContent>(r.Messages[1].Contents[0]).Result);
            Assert.Equal(ObservedChatClientTests.Settings.MaxOutputTokens, r.Options!.MaxOutputTokens);
            Assert.Equal(ObservedChatClientTests.Settings.Temperature, r.Options.Temperature);
        });
        Assert.Equal("original", options.Instructions);
        Assert.Contains("Return final JSON.", fake.Requests[1].Options!.Instructions);
        Assert.Single(events.Items, e => e.Kind == "final-response-repair");
        Assert.Equal(2, events.Items.Count(e => e.Kind == "model-response"));
    }

    [Theory]
    [InlineData(1, 4, 1)]
    [InlineData(2, 1, 1)]
    [InlineData(5, 10, 2)]
    public async Task Repair_respects_attempt_episode_and_single_repair_limits(int attempts, int turns, int expected)
    {
        await using var events = new CapturingEvents();
        var fake = new ScriptedChatClient(Enumerable.Range(0, 5).Select(_ => (object)ScriptedChatClient.Text("")).ToArray());
        using var observed = new ObservedChatClient(fake, ObservedChatClientTests.Settings,
            new RunLimits(turns, 30, 60, attempts), events, "retrieve", getFinalResponseRepair: Repair);
        await Assert.ThrowsAsync<InvalidDataException>(() => observed.GetResponseAsync([new(ChatRole.User, "question")]));
        Assert.Equal(expected, fake.Requests.Count);
    }

    [Fact]
    public async Task One_repair_is_shared_across_tool_rounds_in_an_episode()
    {
        await using var events = new CapturingEvents();
        var fake = new ScriptedChatClient(ScriptedChatClient.Text(""),
            ScriptedChatClient.Call("id", "recall", new() { ["path"] = "/source/test" }),
            ScriptedChatClient.Text(""));
        using var observed = new ObservedChatClient(fake, ObservedChatClientTests.Settings,
            new RunLimits(10, 30, 60, 5), events, "retrieve", getFinalResponseRepair: Repair);
        Assert.Equal(ChatFinishReason.ToolCalls, (await observed.GetResponseAsync([new(ChatRole.User, "question")])).FinishReason);
        await Assert.ThrowsAsync<InvalidDataException>(() => observed.GetResponseAsync([new(ChatRole.User, "question"),
            new(ChatRole.Tool, [new FunctionResultContent("id", "evidence")])]));
        Assert.Equal(3, fake.Requests.Count);
    }

    [Fact]
    public async Task Tool_bearing_stop_response_never_enters_format_repair()
    {
        await using var events = new CapturingEvents();
        var response = ScriptedChatClient.Call("id", "recall", new() { ["path"] = "/source/test" });
        response.FinishReason = ChatFinishReason.Stop;
        var fake = new ScriptedChatClient(response);
        using var observed = new ObservedChatClient(fake, ObservedChatClientTests.Settings,
            ObservedChatClientTests.Limits, events, "retrieve",
            getFinalResponseRepair: _ => throw new InvalidOperationException("Must not inspect tool response"));
        Assert.Same(response, await observed.GetResponseAsync([new(ChatRole.User, "question")]));
        Assert.Single(fake.Requests);
    }

    [Fact]
    public async Task Transport_attempt_consumes_the_same_repair_attempt_budget()
    {
        await using var events = new CapturingEvents();
        var fake = new ScriptedChatClient(new HttpRequestException("connection"),
            ScriptedChatClient.Text(""));
        using var observed = new ObservedChatClient(fake, ObservedChatClientTests.Settings,
            ObservedChatClientTests.Limits, events, "retrieve", timeProvider: new ImmediateTimeProvider(),
            getFinalResponseRepair: Repair);
        await Assert.ThrowsAsync<InvalidDataException>(() => observed.GetResponseAsync([new(ChatRole.User, "question")]));
        Assert.Equal(2, fake.Requests.Count);
        Assert.False(Assert.Single(events.Items, e => e.Kind == "final-response-repair").Data.GetProperty("retry").GetBoolean());
    }

    [Fact]
    public async Task Cancellation_prevents_repair_dispatch()
    {
        await using var events = new CapturingEvents();
        using var cancellation = new CancellationTokenSource();
        var fake = new ScriptedChatClient(ScriptedChatClient.Text(""));
        using var observed = new ObservedChatClient(fake, ObservedChatClientTests.Settings,
            ObservedChatClientTests.Limits, events, "retrieve", getFinalResponseRepair: response => {
                cancellation.Cancel();
                return Repair(response);
            });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            observed.GetResponseAsync([new(ChatRole.User, "question")], cancellationToken: cancellation.Token));
        Assert.Single(fake.Requests);
        Assert.DoesNotContain(events.Items, e => e.Kind == "final-response-repair");
    }

    [Fact]
    public async Task Default_policy_does_not_repair_empty_content()
    {
        await using var events = new CapturingEvents();
        var fake = new ScriptedChatClient(ScriptedChatClient.Text(""));
        using var observed = new ObservedChatClient(fake, ObservedChatClientTests.Settings,
            ObservedChatClientTests.Limits, events, "learn");
        Assert.Equal("", (await observed.GetResponseAsync([new(ChatRole.User, "question")])).Text);
        Assert.Single(fake.Requests);
    }
}
