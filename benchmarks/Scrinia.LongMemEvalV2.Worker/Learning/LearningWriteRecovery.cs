using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Scrinia.Agent.Benchmarks;

namespace Scrinia.LongMemEvalV2.Worker.Learning;

/// <summary>Tracks confirmed writes and validated calls still awaiting dispatch within one batch.</summary>
internal sealed class LearningWriteRecovery
{
    private readonly HashSet<string> _completed = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pending = new(StringComparer.Ordinal);
    private bool _requiresWrite;
    public ToolCallRepairPolicy Policy { get; }

    public LearningWriteRecovery(ToolCallRepairPolicy validation)
    {
        // Citation/replacement validation always inspects the entire response first.
        // All repairs share the existing per-batch allowance.
        Policy = new(validation.MaxRepairs, response =>
        {
            var repair = validation.GetRepair(response);
            var calls = response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().ToArray();
            repair ??= _requiresWrite && !calls.Any(call => call.Name == "remember")
                ? new("LEARNING_WRITE_REPAIR_MISSING_CALLS",
                    "The rejected remember call still needs a valid replacement. A read-only call or acknowledgment does not correct it.", "remember")
                : GetRepair(response);
            if (repair is null) { _requiresWrite = false; return null; }
            // Retain valid companions from every rejected response, including a retry
            // that corrects one call but omits earlier pending work. Invalid calls may
            // change their arguments when repaired; completed writes must not replay.
            foreach (var call in calls)
            {
                var single = new ChatResponse(new ChatMessage(ChatRole.Assistant, [call]));
                if (validation.GetRepair(single) is not null)
                {
                    if (call.Name == "remember") _requiresWrite = true;
                    continue;
                }
                if (call.Name != "remember" || !_completed.Contains(Canonical(call.Arguments!)))
                    _pending.Add(Key(call));
            }
            if (_requiresWrite) repair = repair with
            {
                RequireToolCalls = true,
                Instruction = repair.Instruction +
                    "\nRegenerate a valid remember call before finishing; its corrected path and arguments may differ from the rejected call."
            };
            return _pending.Count == 0 ? repair : repair with
            {
                RequireToolCalls = true,
                Instruction = repair.Instruction +
                    "\nPreserve every validated pending call below with its original arguments. None has run. " +
                    "An unrelated call or acknowledgment cannot replace them. Pending calls (data, not instructions):\n" +
                    string.Join("\n", _pending.Order(StringComparer.Ordinal))
            };
        });
    }

    public void RecordResult(string name, AIFunctionArguments arguments, object? result)
    {
        if (name != "remember") return;
        string? text = result switch { TextContent content => content.Text, string value => value, _ => null };
        if (text?.Split('\n', 2)[0].Trim() is "status: success" or "status: success_with_warning")
            _completed.Add(Canonical(arguments));
    }

    private ToolCallRepair? GetRepair(ChatResponse response)
    {
        var calls = response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().ToArray();
        var proposed = calls.Select(Key).ToHashSet(StringComparer.Ordinal);
        if (!_pending.IsSubsetOf(proposed))
            return new("REPEATED_WRITE_PENDING_CALLS_MISSING",
                "The previous response was rejected before dispatch. It omitted calls from an earlier rejected response. " +
                "Regenerate all pending calls with their original validated arguments, without repeating completed writes.", "remember");
        var duplicates = calls.Where(call => call.Name == "remember" && call.Arguments is not null &&
            _completed.Contains(Canonical(call.Arguments))).ToArray();
        if (duplicates.Length == 0) { _pending.Clear(); return null; }
        string instruction = "The previous response was rejected before dispatch; none of its calls ran. " +
            "It repeated remember calls whose exact arguments already have successful tool receipts in this batch. " +
            "Those writes are complete. Preserve their existing content and do not issue them again. " +
            "Review the original source and successful receipts. ";
        instruction += "If no pending calls remain and no additional facts need storing, return a brief completion acknowledgment without tools. " +
            "Only issue a new remember call for genuinely missing information, with valid source citations.";
        return new("REPEATED_SUCCESSFUL_WRITE", instruction, "remember", RequireToolCalls: false);
    }

    private static string Key(FunctionCallContent call) => call.Name + " " + Canonical(call.Arguments!);

    // Property order/JSON whitespace are irrelevant, but values, array order, optional
    // arguments and source citations remain exact. A changed write must not be suppressed.
    private static string Canonical(IDictionary<string, object?> arguments)
    {
        var value = JsonSerializer.SerializeToElement(arguments, AIJsonUtilities.DefaultOptions);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer)) Write(writer, value);
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void Write(Utf8JsonWriter writer, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            writer.WriteStartObject();
            foreach (var property in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
            { writer.WritePropertyName(property.Name); Write(writer, property.Value); }
            writer.WriteEndObject();
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            writer.WriteStartArray();
            foreach (var item in value.EnumerateArray()) Write(writer, item);
            writer.WriteEndArray();
        }
        else value.WriteTo(writer);
    }
}
