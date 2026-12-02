using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Scrinia.Agent.Benchmarks;
using Scrinia.LongMemEvalV2.Worker.Evidence;
using Scrinia.LongMemEvalV2.Worker.Learning;
using Scrinia.LongMemEvalV2.Worker.Protocol;
using Scrinia.LongMemEvalV2.Worker.Retrieval;
namespace Scrinia.LongMemEvalV2.Worker.Tests;

public sealed class RetrievalTests
{
    private static readonly string[] ReadTools=["list","recall","search"];
    private static readonly int[] InvalidChunks=[999];
    [Fact]
    public async Task Retrieval_passes_configured_request_timeout_to_the_model_client()
    {
        using var fixture = new LearningIntegrationTests.LearningFixture();
        var learn = await fixture.RequestAsync();
        var receipt = await new TrajectoryLearner(_ => new Client((_, _) => Text("Done.")))
            .LearnAsync(learn, CancellationToken.None);
        var request = Request(learn, receipt);
        request = request with { Configuration = request.Configuration with
            { NetworkTimeoutSeconds = 900, EpisodeSeconds = 1800 } };
        var retriever = new EvidenceRetriever(settings => {
            Assert.Equal(900, settings.NetworkTimeoutSeconds);
            return new Client((_, _) => Text(Selection(learn)));
        });
        var result = await retriever.RetrieveEvidenceAsync(request, CancellationToken.None);
        Assert.NotEmpty(result.Items);
        Assert.Equal(receipt.NewSnapshotHash, SnapshotValidator.Fingerprint(learn.StagingPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Retrieval_repairs_final_format_without_replaying_completed_recall(bool empty)
    {
        using var fixture = new LearningIntegrationTests.LearningFixture();
        var learn = await fixture.RequestAsync();
        var receipt = await new TrajectoryLearner(_ => new Client((_, _) => Text("Done."))).LearnAsync(learn, CancellationToken.None);
        var request = Request(learn, receipt);
        int calls = 0;
        var retriever = new EvidenceRetriever(_ => new Client((messages, options) => {
            calls++;
            if (calls == 1)
                return new ChatResponse(new ChatMessage(ChatRole.Assistant, [
                    new FunctionCallContent("read-once", "recall", new Dictionary<string, object?> {
                        ["path"] = SourceCatalog.SourcePath(learn.Trajectory.SourceHash, learn.Fragments[0]) })]))
                    { ModelId = "synthetic", FinishReason = ChatFinishReason.ToolCalls };
            if (calls == 2)
            {
                if (empty)
                    return new ChatResponse(new ChatMessage(ChatRole.Assistant, [
                        new TextContent(""), new TextReasoningContent("Reasoning is not final JSON.")]))
                        { ModelId = "synthetic", FinishReason = ChatFinishReason.Stop,
                          Usage = new() { InputTokenCount = 500, OutputTokenCount = 22 } };
                return Text(Selection(learn).Replace("\"stateIndex\":0", "\"stateIndex\":0,\"chunks\":[1]", StringComparison.Ordinal));
            }
            Assert.Single(messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>());
            Assert.DoesNotContain(messages.SelectMany(m => m.Contents).OfType<TextReasoningContent>(),
                c => c.Text?.Contains("Reasoning is not final JSON.", StringComparison.Ordinal) == true);
            return Text(Selection(learn));
        }));
        var result = await retriever.RetrieveEvidenceAsync(request, CancellationToken.None);
        Assert.Equal(3, calls);
        Assert.Contains(result.Items, item => item.Type == "text" && item.Value.Contains("2026-03-04", StringComparison.Ordinal));
        var rows = File.ReadLines(request.Paths.EventLogPath).Select(line => JsonDocument.Parse(line)).ToArray();
        try
        {
            Assert.Single(rows, row => row.RootElement.GetProperty("kind").GetString() == "tool-intent");
            var repair = Assert.Single(rows, row => row.RootElement.GetProperty("kind").GetString() == "final-response-repair");
            Assert.True(repair.RootElement.GetProperty("data").GetProperty("retry").GetBoolean());
            Assert.Equal(3, rows.Count(row => row.RootElement.GetProperty("kind").GetString() == "model-response"));
            if (empty)
            {
                var failed = Assert.Single(rows, row => row.RootElement.GetProperty("kind").GetString() == "model-response"
                    && row.RootElement.GetRawText().Contains("Reasoning is not final JSON.", StringComparison.Ordinal));
                Assert.Equal(22, failed.RootElement.GetProperty("data").GetProperty("usage").GetProperty("outputTokens").GetInt32());
            }
        }
        finally { foreach (var row in rows) row.Dispose(); }
        Assert.Equal(receipt.NewSnapshotHash, SnapshotValidator.Fingerprint(learn.StagingPath));
    }

    [Theory]
    [InlineData("valid", null)]
    [InlineData("missing-memory", "EVIDENCE_MEMORY_MISSING")]
    [InlineData("bad-chunk", "EVIDENCE_CHUNK_INVALID")]
    [InlineData("invented-source", "EVIDENCE_SOURCE_INVALID")]
    public async Task Failed_exploratory_recall_requires_valid_materialized_final_evidence(string outcome, string? expectedError)
    {
        using var fixture = new LearningIntegrationTests.LearningFixture();
        var learn = await fixture.RequestAsync();
        var receipt = await new TrajectoryLearner(_ => new Client((_, _) => Text("Done."))).LearnAsync(learn, CancellationToken.None);
        var request = Request(learn, receipt);
        int calls = 0;
        var retriever = new EvidenceRetriever(_ => new Client((_, _) => {
            if (++calls == 1)
                return new ChatResponse(new ChatMessage(ChatRole.Assistant, [
                    new FunctionCallContent("missing", "recall", new Dictionary<string, object?> {
                        ["path"] = outcome == "valid" ? "/source/invented" : "/source/invented/000000/000000" })]))
                    { ModelId = "synthetic", FinishReason = ChatFinishReason.ToolCalls };
            string final = outcome switch {
                "missing-memory" => """{"references":[{"kind":"memory","path":"/derived/missing","chunks":[1]}]}""",
                "bad-chunk" => JsonSerializer.Serialize(new { references = new[] {
                    new { kind = "memory", path = SourceCatalog.SourcePath(learn.Trajectory.SourceHash, learn.Fragments[0]), chunks = InvalidChunks } } }),
                "invented-source" => """{"references":[{"kind":"source","sourceId":"invented","stateIndex":0}]}""",
                _ => Selection(learn)
            };
            return Text(final);
        }));
        if (expectedError is null)
        {
            var result = await retriever.RetrieveEvidenceAsync(request, CancellationToken.None);
            Assert.Contains(result.Items, item => item.Type == "text" && item.Value.Contains("2026-03-04", StringComparison.Ordinal));
            Assert.Single(result.Items, item => item.Type == "image");
        }
        else
            Assert.Equal(expectedError, (await Assert.ThrowsAsync<InvalidDataException>(
                () => retriever.RetrieveEvidenceAsync(request, CancellationToken.None))).Message);
        Assert.Equal(2, calls);
        var log = File.ReadAllText(request.Paths.EventLogPath);
        Assert.Contains("NOT_FOUND", log);
        Assert.Contains("\"error\":true", log);
        Assert.Equal(receipt.NewSnapshotHash, SnapshotValidator.Fingerprint(learn.StagingPath));
    }

    [Fact]
    public async Task Retrieval_keeps_current_reasoning_after_real_recall_without_leaking_between_queries()
    {
        using var fixture = new LearningIntegrationTests.LearningFixture();
        var learn = await fixture.RequestAsync();
        var receipt = await new TrajectoryLearner(_ => new Client((_, _) => Text("Done."))).LearnAsync(learn, CancellationToken.None);
        int calls = 0;
        var retriever = new EvidenceRetriever(_ => new Client((messages, _) => {
            calls++;
            if (calls % 2 == 1)
            {
                Assert.DoesNotContain(messages, message => message.Role == ChatRole.Assistant);
                return new ChatResponse(new ChatMessage(ChatRole.Assistant, [
                    new TextReasoningContent("Read the original dated source before selecting evidence."),
                    new FunctionCallContent("read", "recall", new Dictionary<string, object?> {
                        ["path"] = SourceCatalog.SourcePath(learn.Trajectory.SourceHash, learn.Fragments[0]) })]))
                    { ModelId = "synthetic", FinishReason = ChatFinishReason.ToolCalls };
            }
            var assistant = Assert.Single(messages, message => message.Role == ChatRole.Assistant);
            var native = Assert.IsType<OpenAI.Chat.AssistantChatMessage>(assistant.RawRepresentation);
#pragma warning disable SCME0001
            Assert.Equal("Read the original dated source before selecting evidence.", native.Patch.GetString("$.reasoning_content"u8));
#pragma warning restore SCME0001
            Assert.Contains(messages.SelectMany(message => message.Contents), content => content is FunctionResultContent);
            return Text(Selection(learn));
        }));
        for (int i = 0; i < 2; i++)
        {
            var request = Request(learn, receipt);
            request = request with { Paths = request.Paths with { EventLogPath = Path.Combine(fixture.Root, $"reasoning-query-{i}.jsonl") } };
            var result = await retriever.RetrieveEvidenceAsync(request, CancellationToken.None);
            Assert.Contains(result.Items, item => item.Type == "text" && item.Value.Contains("2026-03-04", StringComparison.Ordinal));
        }
        Assert.Equal(4, calls);
        Assert.Equal(receipt.NewSnapshotHash, SnapshotValidator.Fingerprint(learn.StagingPath));
    }

    [Fact]
    public async Task Fresh_read_only_conversations_forward_question_image_and_materialize_real_sources()
    {
        using var fixture=new LearningIntegrationTests.LearningFixture();
        var learn=await fixture.RequestAsync();
        var receipt=await new TrajectoryLearner(_=>new Client((_,_)=>Text("Done."))).LearnAsync(learn,CancellationToken.None);
        var request=Request(learn,receipt);
        int calls=0;
        var retriever=new EvidenceRetriever(_=>new Client((messages,options)=> {
            calls++;
            Assert.Single(messages,m=>m.Role==ChatRole.User);
            Assert.Contains("Synthetic question?",messages.Last(m=>m.Role==ChatRole.User).Text);
            Assert.Single(messages.SelectMany(m=>m.Contents).OfType<DataContent>());
            Assert.Equal(ReadTools,options!.Tools!.Select(t=>t.Name).Order(StringComparer.Ordinal));
            return Text(Selection(learn));
        }));
        for(int i=0;i<2;i++) {
            var current=request with {OperationId=Guid.NewGuid().ToString("N"),Paths=request.Paths with {EventLogPath=Path.Combine(fixture.Root,$"retrieve{i}.jsonl")}};
            var result=await retriever.RetrieveEvidenceAsync(current,CancellationToken.None);
            var selected=result.Selection;
            Assert.Single(selected.References);
            Assert.Contains("source",File.ReadAllText(current.Paths.EventLogPath));
            Assert.Contains("disconnected",File.ReadAllText(current.Paths.EventLogPath));
            Assert.Contains(result.Items,e=>e.Type=="text" && e.Value.Contains("2026-03-04"));
            Assert.Equal(learn.Trajectory.States[0].Screenshot.Path,Assert.Single(result.Items,e=>e.Type=="image").Value);
        }
        Assert.Equal(2,calls);
        Assert.Equal(receipt.NewSnapshotHash,SnapshotValidator.Fingerprint(learn.StagingPath));
    }
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"references\":[],\"answer\":\"invented\"}")]
    [InlineData("{\"references\":[],\"references\":[]}")]
    [InlineData("```json\n{\"references\":[]}\n```")]
    [InlineData("{\"references\":[{\"kind\":\"source\",\"sourceId\":\"fabricated\",\"stateIndex\":0}]}")]
    public void Invalid_or_fabricated_selection_is_rejected(string json)
    {
        Assert.ThrowsAny<Exception>(()=>EvidenceSelection.Parse(json).Validate([]));
    }
    [Theory]
    [InlineData("{\"references\":[{\"kind\":\"memory\",\"path\":\"/derived/note\"}]}")]
    [InlineData("{\"references\":[{\"kind\":\"memory\",\"path\":\"/derived/note\",\"chunks\":null}]}")]
    [InlineData("{\"references\":[{\"kind\":\"memory\",\"path\":\"/derived/note\",\"chunks\":[]}]}")]
    [InlineData("{\"references\":[{\"kind\":\"memory\",\"path\":\"/derived/note\",\"chunks\":[0]}]}")]
    [InlineData("{\"references\":[{\"kind\":\"memory\",\"path\":\"/derived/note\",\"chunks\":[1,1]}]}")]
    public void Memory_selection_never_infers_missing_or_invalid_chunks(string json)
    {
        Assert.ThrowsAny<Exception>(() => EvidenceSelection.Parse(json).Validate([]));
    }

    [Fact]
    public void Only_explicit_empty_selection_is_empty()
    {
        var selection=EvidenceSelection.Parse("{\"references\":[]}");
        selection.Validate([]);
        Assert.Empty(selection.References);
    }
    [Fact]
    public async Task Source_reference_requires_its_record_state_index_while_derived_memory_uses_chunks()
    {
        using var fixture = new LearningIntegrationTests.LearningFixture();
        var learn = await fixture.RequestAsync();
        var catalog = new SourceCatalog { Trajectory = learn.Trajectory, Fragments = learn.Fragments };
        var valid = EvidenceSelection.Parse(Selection(learn));
        valid.Validate([catalog]);
        foreach (var inventedIndex in new[] { 2, 3 })
        {
            var incorrect = new EvidenceSelection([valid.References[0] with { StateIndex = inventedIndex }]);
            Assert.Equal("EVIDENCE_SOURCE_INVALID",
                Assert.Throws<InvalidDataException>(() => incorrect.Validate([catalog])).Message);
        }

        var derived = EvidenceSelection.Parse("""
            {"references":[{"kind":"memory","path":"/derived/trajectory/note","chunks":[1]}]}
            """);
        derived.Validate([catalog]);
        Assert.Null(Assert.Single(derived.References).StateIndex);
    }
    [Fact]
    public async Task Trajectory_metadata_hash_is_not_a_fragment_source_id()
    {
        using var fixture = new LearningIntegrationTests.LearningFixture();
        var learn = await fixture.RequestAsync();
        var catalog = new SourceCatalog { Trajectory = learn.Trajectory, Fragments = learn.Fragments };
        var invalid = new EvidenceSelection([
            new("source", SourceId: learn.Trajectory.SourceHash, StateIndex: 0)
        ]);
        Assert.Equal("EVIDENCE_SOURCE_INVALID",
            Assert.Throws<InvalidDataException>(() => invalid.Validate([catalog])).Message);

        var metadata = new EvidenceSelection([
            new("memory", Path: "/source/" + learn.Trajectory.SourceHash + "/trajectory", Chunks: [1])
        ]);
        metadata.Validate([catalog]);
    }

    [Theory]
    [InlineData(false,40,5,2)]
    [InlineData(true,40,5,2)]
    [InlineData(false,1,5,1)]
    [InlineData(true,40,1,1)]
    public async Task Retrieve_recovers_loop_or_truncation_with_shared_limits(bool loop,int requests,int attempts,int expectedCalls)
    {
        using var fixture=new LearningIntegrationTests.LearningFixture();var learn=await fixture.RequestAsync();
        var receipt=await new TrajectoryLearner(_=>new Client((_,_)=>Text("Done."))).LearnAsync(learn,CancellationToken.None);
        var request=Request(learn,receipt) with {Configuration=learn.Configuration with {MaxModelRequests=requests,MaxAttempts=attempts}};
        int calls=0;
        var retriever=new EvidenceRetriever(_=>new Client((_,_)=> {
            calls++;
            if(calls>1)return Text("{\"references\":[]}");
            IList<AIContent> contents=loop
                ? [new TextReasoningContent(string.Join("\n\n",Enumerable.Repeat("I have identified the relevant facts and should now store them using the available memory tool. Before doing so I will reconsider the same selection once more, although no new information has appeared.",30))),new TextContent("")]
                : [new FunctionCallContent("partial","recall",null)];
            return new ChatResponse(new ChatMessage(ChatRole.Assistant,contents)) {ModelId="synthetic",FinishReason=ChatFinishReason.Length,Usage=new(){OutputTokenCount=16384}};
        }));
        if(expectedCalls==2)Assert.Empty((await retriever.RetrieveAsync(request,CancellationToken.None)).References);
        else await Assert.ThrowsAsync<InvalidDataException>(()=>retriever.RetrieveAsync(request,CancellationToken.None));
        Assert.Equal(expectedCalls,calls);
        Assert.Contains(loop?"reasoning-loop":"truncated-tool-call",File.ReadAllText(request.Paths.EventLogPath));
    }
    [Fact]
    public async Task Drift_and_mutation_calls_fail_before_dispatch_and_never_return_empty_success()
    {
        using var fixture=new LearningIntegrationTests.LearningFixture();var learn=await fixture.RequestAsync();
        var receipt=await new TrajectoryLearner(_=>new Client((_,_)=>Text("Done."))).LearnAsync(learn,CancellationToken.None);
        var request=Request(learn,receipt);int calls=0;
        var drift=new EvidenceRetriever(_=>new Client((_,_)=>{calls++;return Text("{\"references\":[]}");}));
        await Assert.ThrowsAsync<InvalidDataException>(()=>drift.RetrieveAsync(request with {Retrieval=request.Retrieval with {CatalogHash=new string('e',64)}},CancellationToken.None));
        Assert.Equal(0,calls);File.Delete(request.Paths.EventLogPath);
        var mutation=new EvidenceRetriever(_=>new Client((_,_)=>new ChatResponse(new ChatMessage(ChatRole.Assistant,[new FunctionCallContent("mutation","remember",new Dictionary<string,object?> {["path"]="/derived/evil",["content"]="evil"})])) {ModelId="synthetic",FinishReason=ChatFinishReason.ToolCalls}));
        await Assert.ThrowsAsync<InvalidDataException>(()=>mutation.RetrieveAsync(request,CancellationToken.None));
        var log=File.ReadAllText(request.Paths.EventLogPath);
        Assert.Contains("model-response",log);
        Assert.Contains("remember",log);
        Assert.Contains("/derived/evil",log);
        Assert.DoesNotContain("tool-intent",log);
        Assert.Equal(receipt.NewSnapshotHash,SnapshotValidator.Fingerprint(learn.StagingPath));
    }
    internal static RetrieveRequest Request(LearnRequest learn,LearningReceipt receipt)=>new() {
        Version=1,Operation="retrieve",OperationId=Guid.NewGuid().ToString("N"),Configuration=learn.Configuration,
        Paths=learn.Paths with {EventLogPath=Path.Combine(learn.Paths.Root,"retrieve.jsonl")},SnapshotPath=learn.StagingPath,
        ExpectedFingerprint=receipt.NewSnapshotHash,Question="Synthetic question?",QuestionImage=learn.Trajectory.States[0].Screenshot,
        Retrieval=new() {Executable=learn.Learning.Executable,PrefixArguments=learn.Learning.PrefixArguments,
            CatalogHash=learn.Learning.CatalogHash,InstructionsHash=SourceCatalog.Hash(Encoding.UTF8.GetBytes(RetrievalInstructions.Text))}};
    internal static string Selection(LearnRequest learn)=>"{\"references\":[{\"kind\":\"source\",\"sourceId\":\""+learn.Fragments[0].SourceId+"\",\"stateIndex\":0}]}";
    internal static ChatResponse Text(string value)=>new(new ChatMessage(ChatRole.Assistant,value)){ModelId="synthetic",FinishReason=ChatFinishReason.Stop,Usage=new(){InputTokenCount=500,OutputTokenCount=10}};
    internal sealed class Client(Func<IEnumerable<ChatMessage>,ChatOptions?,ChatResponse> respond):IChatClient {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,ChatOptions? options=null,CancellationToken cancellationToken=default)=>Task.FromResult(respond(messages,options));
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,ChatOptions? options=null,CancellationToken cancellationToken=default)=>throw new NotSupportedException();
        public object? GetService(Type type,object? key=null)=>null;
        public void Dispose(){}
    }
}
