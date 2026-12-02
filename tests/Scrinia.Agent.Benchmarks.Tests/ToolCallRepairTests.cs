using Microsoft.Extensions.AI;

namespace Scrinia.Agent.Benchmarks.Tests;

public sealed class ToolCallRepairTests
{
    private static ToolCallRepairPolicy Policy => new(2, response =>
        response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Any(c => c.Name == "invalid")
            ? new("INVALID_CITATION", "Regenerate only undispatched calls with valid citations.") : null);

    private static ChatResponse Invalid() => ScriptedChatClient.Call("bad", "invalid", []);

    [Fact]
    public async Task Repair_preserves_prior_results_counts_usage_and_never_returns_rejected_calls()
    {
        await using var events = new CapturingEvents();
        var bad = Invalid();
        bad.Usage = new() { InputTokenCount = 10, OutputTokenCount = 2 };
        var corrected = ScriptedChatClient.Call("fixed", "remember", []);
        corrected.Usage = new() { InputTokenCount = 20, OutputTokenCount = 3 };
        var fake = new ScriptedChatClient(bad, corrected);
        using var observed = new ObservedChatClient(fake, ObservedChatClientTests.Settings, new(10, 30, 60, 5),
            events, "learn", toolCallRepairPolicy: Policy);
        var result = await observed.GetResponseAsync([new(ChatRole.User, "evidence"),
            new(ChatRole.Tool, [new FunctionResultContent("earlier", "already committed")])]);
        Assert.Same(corrected, result);
        Assert.Equal(new UsageTotals(30, 5), observed.Usage);
        Assert.Equal(2, observed.ModelRequests);
        Assert.Equal(3, fake.Requests[1].Messages.Length);
        Assert.Equal("already committed", Assert.IsType<FunctionResultContent>(fake.Requests[1].Messages[1].Contents[0]).Result);
        Assert.DoesNotContain(fake.Requests[1].Messages.SelectMany(m => m.Contents), c => c is FunctionCallContent);
        Assert.Equal("Regenerate only undispatched calls with valid citations.", fake.Requests[1].Messages[2].Text);
        Assert.Equal(2, events.Items.Count(e => e.Kind == "model-response"));
    }

    [Theory]
    [InlineData(5, 10, 3)]
    [InlineData(2, 10, 2)]
    [InlineData(5, 1, 1)]
    public async Task Repair_obeys_episode_attempt_and_two_repair_bounds(int attempts, int turns, int expected)
    {
        await using var events = new CapturingEvents();
        var fake = new ScriptedChatClient(Invalid(), Invalid(), Invalid(), Invalid());
        using var observed = new ObservedChatClient(fake, ObservedChatClientTests.Settings, new(turns, 30, 60, attempts),
            events, "learn", toolCallRepairPolicy: Policy);
        await Assert.ThrowsAsync<InvalidDataException>(() => observed.GetResponseAsync([new(ChatRole.User, "evidence")]));
        Assert.Equal(expected, observed.ModelRequests);
        Assert.False(events.Items.Last(e => e.Kind == "tool-call-repair").Data.GetProperty("retry").GetBoolean());
    }

    [Fact]
    public async Task Repair_budget_is_shared_across_tool_rounds()
    {
        await using var events = new CapturingEvents();
        var fake = new ScriptedChatClient(Invalid(), ScriptedChatClient.Call("a", "remember", []),
            Invalid(), ScriptedChatClient.Call("b", "remember", []), Invalid());
        using var observed = new ObservedChatClient(fake, ObservedChatClientTests.Settings, new(10, 30, 60, 5),
            events, "learn", toolCallRepairPolicy: Policy);
        await observed.GetResponseAsync([new(ChatRole.User, "batch")]);
        await observed.GetResponseAsync([new(ChatRole.User, "batch"), new(ChatRole.Tool, [new FunctionResultContent("a", "done")])]);
        await Assert.ThrowsAsync<InvalidDataException>(() => observed.GetResponseAsync([new(ChatRole.User, "batch"),
            new(ChatRole.Tool, [new FunctionResultContent("b", "done")])]));
        Assert.Equal(5, observed.ModelRequests);
        Assert.Equal([true, true, false], events.Items.Where(e => e.Kind == "tool-call-repair").Select(e => e.Data.GetProperty("retry").GetBoolean()));
    }

    [Fact]
    public async Task Transport_and_validation_share_attempt_allowance()
    {
        await using var events = new CapturingEvents();
        var fake = new ScriptedChatClient(new HttpRequestException("endpoint unavailable"), Invalid(), ScriptedChatClient.Call("fixed", "remember", []));
        using var observed = new ObservedChatClient(fake, ObservedChatClientTests.Settings, new(10, 30, 60, 2),
            events, "learn", timeProvider: new ImmediateTimeProvider(), toolCallRepairPolicy: Policy);
        await Assert.ThrowsAsync<InvalidDataException>(() => observed.GetResponseAsync([new(ChatRole.User, "evidence")]));
        Assert.Equal(2, observed.ModelRequests);
        Assert.Null(observed.Usage.InputTokens);
        Assert.False(Assert.Single(events.Items, e => e.Kind == "tool-call-repair").Data.GetProperty("retry").GetBoolean());
    }

    [Fact]
    public async Task Acknowledgment_cannot_silently_drop_rejected_calls()
    {
        await using var events = new CapturingEvents();
        var fake = new ScriptedChatClient(Invalid(), ScriptedChatClient.Text("Done."));
        using var observed = new ObservedChatClient(fake, ObservedChatClientTests.Settings, new(10, 30, 60, 5),
            events, "learn", toolCallRepairPolicy: Policy);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => observed.GetResponseAsync([new(ChatRole.User, "evidence")]));
        Assert.Equal("TOOL_CALL_REPAIR_MISSING_CALLS", error.Message);
        Assert.Equal(2, observed.ModelRequests);
    }

    [Fact]
    public async Task Cancellation_during_validation_prevents_repair_request()
    {
        await using var events = new CapturingEvents();
        using var cancel = new CancellationTokenSource();
        var fake = new ScriptedChatClient(Invalid());
        using var observed = new ObservedChatClient(fake, ObservedChatClientTests.Settings, new(10, 30, 60, 5),
            events, "learn", toolCallRepairPolicy: new(2, response => { cancel.Cancel(); return Policy.GetRepair(response); }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => observed.GetResponseAsync([new(ChatRole.User, "evidence")], cancellationToken: cancel.Token));
        Assert.Single(fake.Requests);
        Assert.DoesNotContain(events.Items, e => e.Kind == "tool-call-repair");
    }
}
