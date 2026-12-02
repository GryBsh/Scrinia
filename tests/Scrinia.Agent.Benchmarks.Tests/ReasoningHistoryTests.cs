using System.Net;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Scrinia.Agent.Benchmarks.Tests;

public sealed class ReasoningHistoryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Opt_in_preserves_reasoning_alongside_current_text_and_tool_arguments_on_wire(bool preserve)
    {
        var call = new FunctionCallContent("current-call", "recall", new Dictionary<string, object?> { ["path"] = "/source/current" })
        {
            InformationalOnly = true,
            RawRepresentation = OpenAI.Chat.ChatToolCall.CreateFunctionToolCall("old-call", "forget", BinaryData.FromString("{\"path\":\"/stale\"}"))
        };
        var assistant = new ChatMessage(ChatRole.Assistant,
            [new TextReasoningContent("Find the dated source.\nKeep its qualifier."), new TextContent("Reading the source."), call]);
        ChatMessage[] history = [new(ChatRole.User, "Find evidence"), assistant, new(ChatRole.Tool, [new FunctionResultContent("current-call", "source text")])];

        using var body = await CaptureAsync(history, preserve);

        var sent = body.RootElement.GetProperty("messages")[1];
        if (preserve) Assert.Equal("Find the dated source.\nKeep its qualifier.", sent.GetProperty("reasoning_content").GetString());
        else Assert.False(sent.TryGetProperty("reasoning_content", out _));
        Assert.Equal("Reading the source.", sent.GetProperty("content").GetString());
        var sentCall = Assert.Single(sent.GetProperty("tool_calls").EnumerateArray());
        Assert.Equal("current-call", sentCall.GetProperty("id").GetString());
        Assert.Equal("recall", sentCall.GetProperty("function").GetProperty("name").GetString());
        using var arguments = JsonDocument.Parse(sentCall.GetProperty("function").GetProperty("arguments").GetString()!);
        Assert.Equal("/source/current", arguments.RootElement.GetProperty("path").GetString());
        Assert.Null(assistant.RawRepresentation);
        Assert.Same(call, assistant.Contents[2]);
        Assert.Equal("Reading the source.", assistant.Text);
    }

    [Fact]
    public async Task Edited_history_does_not_restore_stale_raw_text_or_removed_tool_calls()
    {
        var stale = new OpenAI.Chat.AssistantChatMessage("stale visible text");
        stale.ToolCalls.Add(OpenAI.Chat.ChatToolCall.CreateFunctionToolCall("deleted", "forget", BinaryData.FromString("{}")));
        var assistant = new ChatMessage(ChatRole.Assistant, [new TextReasoningContent("Current reasoning"), new TextContent("Edited visible text")])
            { RawRepresentation = stale };

        using var body = await CaptureAsync([new(ChatRole.User, "Question"), assistant], true);

        var sent = body.RootElement.GetProperty("messages")[1];
        Assert.Equal("Edited visible text", sent.GetProperty("content").GetString());
        Assert.Equal("Current reasoning", sent.GetProperty("reasoning_content").GetString());
        Assert.False(sent.TryGetProperty("tool_calls", out _));
        Assert.Same(stale, assistant.RawRepresentation);
        Assert.Equal("stale visible text", stale.Content[0].Text);
        Assert.Single(stale.ToolCalls);
    }

    [Fact]
    public async Task Prior_user_turn_reasoning_is_not_added_to_current_request()
    {
        using var body = await CaptureAsync([
            new(ChatRole.User, "Previous question"),
            new(ChatRole.Assistant, [new TextReasoningContent("Previous private reasoning"), new TextContent("Previous answer")]),
            new(ChatRole.User, "Current question"),
            new(ChatRole.Assistant, [new TextReasoningContent("Current reasoning"), new TextContent("Current answer")])], true);

        var messages = body.RootElement.GetProperty("messages");
        Assert.False(messages[1].TryGetProperty("reasoning_content", out _));
        Assert.Equal("Current reasoning", messages[3].GetProperty("reasoning_content").GetString());
        using var fresh = await CaptureAsync([new(ChatRole.User, "Independent question")], true);
        Assert.DoesNotContain("reasoning_content", fresh.RootElement.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unsupported_reasoning_history_content_fails_before_provider_request()
    {
        using var handler = new CaptureHandler();
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => CaptureAsync([
            new(ChatRole.User, "Question"),
            new(ChatRole.Assistant, [new TextReasoningContent("Reasoning"), new DataContent(new byte[] { 1, 2, 3 }, "image/png")])], true, handler));
        Assert.Equal("REASONING_HISTORY_UNSUPPORTED_CONTENT", error.Message);
        Assert.Null(handler.Body);
    }

    private static async Task<JsonDocument> CaptureAsync(ChatMessage[] messages, bool preserve, CaptureHandler? supplied = null)
    {
        string variable = "OFFLINE_REASONING_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(variable, "offline-placeholder");
        try
        {
            using var handler = supplied ?? new CaptureHandler();
            using var http = new HttpClient(handler);
            var settings = ObservedChatClientTests.Settings with { ApiKeyEnvironmentVariable = variable };
            await using var events = new CapturingEvents();
            using var observed = new ObservedChatClient(ModelClientFactory.Create(settings, http), settings,
                ObservedChatClientTests.Limits, events, "retrieve", preserveReasoningHistory: preserve);
            await observed.GetResponseAsync(messages);
            return JsonDocument.Parse(handler.Body!);
        }
        finally { Environment.SetEnvironmentVariable(variable, null); }
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public string? Body { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"id":"offline","object":"chat.completion","created":1,"model":"fixture","choices":[{"index":0,"message":{"role":"assistant","content":"done"},"finish_reason":"stop"}]}""",
                    System.Text.Encoding.UTF8, "application/json")
            };
        }
    }
}
