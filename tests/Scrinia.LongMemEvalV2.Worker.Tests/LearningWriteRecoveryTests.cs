using Microsoft.Extensions.AI;
using Scrinia.LongMemEvalV2.Worker.Learning;
namespace Scrinia.LongMemEvalV2.Worker.Tests;

public sealed class LearningWriteRecoveryTests
{
    [Theory]
    [InlineData("status: success\ncontent: saved", true)]
    [InlineData("status: success_with_warning\ncontent: committed; delivery failed", true)]
    [InlineData("status: warning\ncontent: unknown", false)]
    [InlineData("status: error\ncontent: not committed", false)]
    [InlineData("unknown", false)]
    public void Only_confirmed_commit_statuses_enter_the_ledger(string status, bool expectedDuplicate)
    {
        var recovery = new LearningWriteRecovery(LearningInstructions.RepairPolicy("trajectory", ["source"]));
        var args = new AIFunctionArguments {
            ["path"] = "/derived/trajectory/note", ["description"] = "Source facts",
            ["content"] = new string[] { "A source fact." },
            ["attributes"] = new Dictionary<string,string[]> { ["source"] = ["source"] } };
        recovery.RecordResult("remember", args, new TextContent(status));
        var response = new ChatResponse(new ChatMessage(ChatRole.Assistant,
            [new FunctionCallContent("new-id", "remember", args)])) { FinishReason = ChatFinishReason.ToolCalls };
        Assert.Equal(expectedDuplicate, recovery.Policy.GetRepair(response) is not null);
        var nextBatch = new LearningWriteRecovery(LearningInstructions.RepairPolicy("trajectory", ["source"]));
        Assert.Null(nextBatch.Policy.GetRepair(response));
    }
}
