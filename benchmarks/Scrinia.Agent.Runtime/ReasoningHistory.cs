using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenAI.Chat;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace Scrinia.Agent.Benchmarks;

internal static class ReasoningHistory
{
    public static ChatMessage[] PreserveCurrentTurn(ChatMessage[] history)
    {
        var result = (ChatMessage[])history.Clone();
        int lastUser = Array.FindLastIndex(history, message => message.Role == ChatRole.User);
        if (lastUser < 0) return result;
        for (int i = lastUser + 1; i < history.Length; i++)
        {
            var message = history[i];
            if (message.Role != ChatRole.Assistant || !message.Contents.OfType<TextReasoningContent>().Any(content => !string.IsNullOrEmpty(content.Text)))
                continue;
            // Rebuild from current contents, never from a possibly stale raw completion.
            // This V2 boundary supports text/reasoning/tool calls, not opaque multimodal history.
            if (message.AuthorName is not null) throw new InvalidDataException("REASONING_HISTORY_UNSUPPORTED_CONTENT");
            List<ChatMessageContentPart> text = [];
            List<ChatToolCall> calls = [];
            var reasoning = new StringBuilder();
            foreach (var content in message.Contents)
            {
                switch (content)
                {
                    case TextReasoningContent thought:
                        reasoning.Append(thought.Text);
                        break;
                    case TextContent visible:
                        text.Add(ChatMessageContentPart.CreateTextPart(visible.Text));
                        break;
                    case FunctionCallContent call when call.Exception is null:
                        // Use the same parsed-argument serialization as the pinned MEAI adapter.
                        calls.Add(ChatToolCall.CreateFunctionToolCall(call.CallId, call.Name,
                            BinaryData.FromBytes(JsonSerializer.SerializeToUtf8Bytes(call.Arguments,
                                AIJsonUtilities.DefaultOptions.GetTypeInfo(typeof(IDictionary<string, object?>))))));
                        break;
                    default:
                        throw new InvalidDataException("REASONING_HISTORY_UNSUPPORTED_CONTENT");
                }
            }
            var native = text.Count > 0 ? new AssistantChatMessage(text)
                : calls.Count > 0 ? new AssistantChatMessage(calls) : new AssistantChatMessage(string.Empty);
            if (text.Count > 0) foreach (var call in calls) native.ToolCalls.Add(call);
#pragma warning disable SCME0001 // Preserve a provider extension through the SDK's supported JSON patch API.
            native.Patch.Set("$.reasoning_content"u8, reasoning.ToString());
#pragma warning restore SCME0001
            var clone = message.Clone();
            clone.RawRepresentation = native;
            result[i] = clone;
        }
        return result;
    }
}
