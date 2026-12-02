using Microsoft.Extensions.AI;
using System.Text.Json;
using Scrinia.Agent.Benchmarks;
using Scrinia.LongMemEvalV2.Worker.Evidence;
namespace Scrinia.LongMemEvalV2.Worker.Retrieval;
public static class RetrievalInstructions
{
    public static string Text {get;}=Read();
    public static IReadOnlySet<string> AllowedTools {get;}=new HashSet<string>(["search","list","recall"],StringComparer.Ordinal);
    private const string FormatReminder = """
        Return the evidence selection in final content, not only in reasoning. It must be one bare JSON object with exactly the key "references".
        Each memory reference has exactly "kind", "path", "chunks"; each source reference has exactly "kind", "sourceId", "stateIndex".
        Do not add chunks or path to source references. Do not add sourceId or stateIndex to memory references.
        Use only evidence already recalled or obtained with the permitted read tools. Do not answer the question or invent references.
        """;
    public static FinalResponseRepair? GetFinalResponseRepair(ChatResponse response)
    {
        string? text=response.Messages.LastOrDefault(m=>m.Role==ChatRole.Assistant)?.Text;
        if(string.IsNullOrWhiteSpace(text))return new("empty-final-content",FormatReminder);
        try { _=EvidenceSelection.Parse(text);return null; }
        catch(Exception error) when(error is JsonException or InvalidDataException or InvalidOperationException
            or KeyNotFoundException or FormatException or OverflowException)
        {
            // Shape only: catalog validity and evidence sufficiency never supply retry feedback.
            return new("invalid-final-json-schema",FormatReminder);
        }
    }
    private static string Read() {
        using var stream=typeof(RetrievalInstructions).Assembly.GetManifestResourceStream("Scrinia.LongMemEvalV2.Worker.Retrieval.retrieval-instructions.txt")!;
        using var reader=new StreamReader(stream);return reader.ReadToEnd();
    }
    public static void GuardResponse(ChatResponse response) {
        if(response.Messages.SelectMany(m=>m.Contents).OfType<FunctionCallContent>().Any(call=>!AllowedTools.Contains(call.Name)))
            throw new InvalidDataException("RETRIEVAL_MUTATION_FORBIDDEN");
    }
    public static void Guard(string name,AIFunctionArguments arguments) {
        if(!AllowedTools.Contains(name))throw new InvalidDataException("RETRIEVAL_MUTATION_FORBIDDEN");
        if(name=="recall") {
            string? path=arguments.TryGetValue("path",out var value)?value?.ToString():null;
            if(path is null || !(path.StartsWith("/source/",StringComparison.Ordinal)||path.StartsWith("/derived/",StringComparison.Ordinal))
                || path.Contains("..",StringComparison.Ordinal)||path.Contains('\\')||path.Contains(':'))
                throw new InvalidDataException("RETRIEVAL_PATH_FORBIDDEN");
        }
    }
}
