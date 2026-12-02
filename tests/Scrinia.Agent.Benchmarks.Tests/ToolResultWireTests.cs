using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Scrinia.Agent.Benchmarks.Tests;

public sealed class ToolResultWireTests
{
    [Fact]
    public async Task Successful_mcp_text_reaches_the_model_verbatim_without_an_ai_content_json_wrapper()
    {
        using var temp = new ScratchDirectory();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var payload = ScriniaMcpSessionTests.Payload();
        var paths = new AttemptWorkspace().Create(Path.Combine(temp.Root, "run"), 1, 1, payload);
        await using var events = new CapturingEvents();
        await using var session = await ScriniaMcpSession.OpenAsync(payload, paths, events, deadline.Token);
        var variable = "OFFLINE_TOOL_WIRE_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(variable, "offline-placeholder");
        try
        {
            using var handler = new WriteThenFinish();
            using var http = new HttpClient(handler);
            var settings = ObservedChatClientTests.Settings with { ApiKeyEnvironmentVariable = variable };
            var result = await new RuntimeAgentEpisode(s => ModelClientFactory.Create(s, http))
                .RunAsync(new("learn", "Store the supplied synthetic fact.", [new(ChatRole.User, "The invented item is blue.")],
                    new HashSet<string> { "remember" }, true, true, null),
                    session, settings, new(5, 90, 90, 2), events, deadline.Token);

            Assert.Equal("Learned.", result.FinalText);
            Assert.Equal(1, result.ToolCalls);
            using var sent = JsonDocument.Parse(handler.Followup!);
            var tool = Assert.Single(sent.RootElement.GetProperty("messages").EnumerateArray(),
                message => message.GetProperty("role").GetString() == "tool");
            var text = tool.GetProperty("content").GetString();
            Assert.StartsWith("status: success", text);
            var evidence = Assert.Single(events.Items, item => item.Kind == "tool-result");
            Assert.Equal(evidence.Data.GetProperty("result").GetProperty("text").GetString(), text);
            Assert.Equal("stored-once", tool.GetProperty("tool_call_id").GetString());
        }
        finally { Environment.SetEnvironmentVariable(variable, null); }
    }

    private sealed class WriteThenFinish : HttpMessageHandler
    {
        private int _calls;
        public string? Followup { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            int call = ++_calls;
            Assert.InRange(call, 1, 2);
            if (call == 2) Followup = await request.Content!.ReadAsStringAsync(ct);
            string response = call == 1
                ? """{"id":"first","object":"chat.completion","created":1,"model":"fixture","choices":[{"index":0,"message":{"role":"assistant","content":null,"tool_calls":[{"id":"stored-once","type":"function","function":{"name":"remember","arguments":"{\"path\":\"/facts/wire\",\"description\":\"Synthetic item color\",\"content\":[\"The invented item is blue.\"]}"}}]},"finish_reason":"tool_calls"}],"usage":{"prompt_tokens":100,"completion_tokens":50,"total_tokens":150}}"""
                : """{"id":"second","object":"chat.completion","created":1,"model":"fixture","choices":[{"index":0,"message":{"role":"assistant","content":"Learned."},"finish_reason":"stop"}],"usage":{"prompt_tokens":200,"completion_tokens":10,"total_tokens":210}}""";
            return new(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
        }
    }
}
