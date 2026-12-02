using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Scrinia.Agent.Benchmarks;
using Scrinia.Core;
using Scrinia.Core.Models;
using Scrinia.LongMemEvalV2.Worker.Evidence;
using Scrinia.LongMemEvalV2.Worker.Learning;
using Scrinia.LongMemEvalV2.Worker.Protocol;
namespace Scrinia.LongMemEvalV2.Worker.Tests;

public sealed class LearningIntegrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Successful_duplicate_is_repaired_without_appending_and_can_acknowledge(bool reorder)
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync();
        string path = "/derived/" + request.Trajectory.SourceHash + "/date";
        int calls = 0;
        var learner = new TrajectoryLearner(_ => new FakeClient(messages =>
        {
            calls++;
            if (calls <= 2) {
                var response = FakeClient.Call(path, request.Fragments[0].SourceId);
                if (reorder && calls == 2) {
                    var arguments = response.Messages[0].Contents.OfType<FunctionCallContent>().Single().Arguments!;
                    var reversed = arguments.Reverse().ToArray();
                    arguments.Clear();
                    foreach (var entry in reversed) arguments.Add(entry.Key, entry.Value);
                }
                return response;
            }
            Assert.Single(messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>());
            return FakeClient.Text("Learned.");
        }));
        var receipt = await learner.LearnAsync(request, CancellationToken.None);
        Assert.Equal(3, calls);
        Assert.Single(ReadEvents(request, "tool-intent"));
        Assert.Equal("REPEATED_SUCCESSFUL_WRITE", Assert.Single(ReadEvents(request, "tool-call-repair")).GetProperty("reason").GetString());
        await new SnapshotValidator().ValidateAsync(request.StagingPath, receipt.NewSnapshotHash, CancellationToken.None);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Mixed_duplicate_response_preserves_new_work_and_cannot_acknowledge_it_away(bool omitNewCall)
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync();
        string path = "/derived/" + request.Trajectory.SourceHash + "/date";
        int calls = 0;
        var learner = new TrajectoryLearner(_ => new FakeClient(_ =>
        {
            calls++;
            if (calls == 1) return FakeClient.Call(path, request.Fragments[0].SourceId);
            if (calls == 2) {
                var response = FakeClient.Call(path, request.Fragments[0].SourceId);
                response.Messages[0].Contents.Add(FakeClient.Call(path + "-new", request.Fragments[0].SourceId).Messages[0].Contents[0]);
                return response;
            }
            if (calls == 3 && !omitNewCall) return FakeClient.Call(path + "-new", request.Fragments[0].SourceId);
            return FakeClient.Text("Learned.");
        }));
        if (omitNewCall) {
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => learner.LearnAsync(request, CancellationToken.None));
            Assert.Equal("TOOL_CALL_REPAIR_MISSING_CALLS", error.Message);
            Assert.Single(ReadEvents(request, "tool-intent"));
        } else {
            await learner.LearnAsync(request, CancellationToken.None);
            Assert.Equal([path, path + "-new"], ReadEvents(request, "tool-intent").Select(e => e.GetProperty("arguments").GetProperty("path").GetString()));
        }
    }

    [Fact]
    public async Task Mixed_duplicate_repair_cannot_replace_pending_write_with_an_unrelated_read()
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync();
        string path = "/derived/" + request.Trajectory.SourceHash + "/date";
        int calls = 0;
        var learner = new TrajectoryLearner(_ => new FakeClient(_ => {
            calls++;
            if (calls == 1) return FakeClient.Call(path, request.Fragments[0].SourceId);
            if (calls == 2) {
                var response = FakeClient.Call(path, request.Fragments[0].SourceId);
                response.Messages[0].Contents.Add(FakeClient.Call(path + "-pending", request.Fragments[0].SourceId).Messages[0].Contents[0]);
                return response;
            }
            if (calls == 3) return new ChatResponse(new ChatMessage(ChatRole.Assistant,
                [new FunctionCallContent("read", "recall", new Dictionary<string,object?> { ["path"] = path })]))
                {FinishReason=ChatFinishReason.ToolCalls,ModelId="synthetic",Usage=new(){InputTokenCount=500,OutputTokenCount=50}};
            return FakeClient.Text("Learned.");
        }));
        await Assert.ThrowsAsync<InvalidDataException>(() => learner.LearnAsync(request, CancellationToken.None));
        Assert.Single(ReadEvents(request, "tool-intent"));
        Assert.False(Directory.Exists(Path.Combine(request.StagingPath, "catalogs")));
    }

    [Fact]
    public async Task Repeated_successful_writes_exhaust_two_repairs_without_further_mutation()
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync();
        int calls = 0;
        var learner = new TrajectoryLearner(_ => new FakeClient(_ => {
            calls++;
            if (calls > 5) throw new InvalidOperationException("Unbounded duplicate loop.");
            return FakeClient.Call("/derived/" + request.Trajectory.SourceHash + "/date", request.Fragments[0].SourceId);
        }));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => learner.LearnAsync(request, CancellationToken.None));
        Assert.Equal("REPEATED_SUCCESSFUL_WRITE", error.Message);
        Assert.Equal(4, calls);
        Assert.Single(ReadEvents(request, "tool-intent"));
        Assert.Equal([true, true, false], ReadEvents(request, "tool-call-repair").Select(e => e.GetProperty("retry").GetBoolean()));
        Assert.False(Directory.Exists(Path.Combine(request.StagingPath, "catalogs")));
    }

    [Fact]
    public async Task Changed_content_and_source_citations_are_not_duplicates()
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync(twoBatches: true);
        int batches = 0;
        var learner = new TrajectoryLearner(_ => {
            int batch = batches++, calls = 0;
            return new FakeClient(_ => {
                calls++;
                if (calls > 2) return FakeClient.Text("Learned.");
                var response = FakeClient.Call("/derived/" + request.Trajectory.SourceHash + "/date", request.Fragments[batch].SourceId);
                if (calls == 2) response.Messages[0].Contents.OfType<FunctionCallContent>().Single().Arguments!["content"] =
                    JsonDocument.Parse("[\"A distinct correction with a qualifier.\"]").RootElement;
                return response;
            });
        });
        await learner.LearnAsync(request, CancellationToken.None);
        Assert.Equal(4, ReadEvents(request, "tool-intent").Length);
        Assert.Empty(ReadEvents(request, "tool-call-repair"));
    }

    [Fact]
    public async Task Duplicate_and_citation_rejections_share_the_existing_repair_allowance()
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync();
        int calls = 0;
        var learner = new TrajectoryLearner(_ => new FakeClient(_ => {
            calls++;
            return FakeClient.Call("/derived/" + request.Trajectory.SourceHash + "/date",
                calls == 2 ? "invalid-source" : request.Fragments[0].SourceId);
        }));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => learner.LearnAsync(request, CancellationToken.None));
        Assert.Equal("REPEATED_SUCCESSFUL_WRITE", error.Message);
        Assert.Equal(4, calls);
        Assert.Single(ReadEvents(request, "tool-intent"));
        Assert.Equal([true, true, false], ReadEvents(request, "tool-call-repair").Select(e => e.GetProperty("retry").GetBoolean()));
    }

    [Fact]
    public async Task Learning_passes_configured_request_timeout_to_the_model_client()
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync();
        request = request with { Configuration = request.Configuration with
            { NetworkTimeoutSeconds = 900, EpisodeSeconds = 1800 } };
        var learner = new TrajectoryLearner(settings => {
            Assert.Equal(900, settings.NetworkTimeoutSeconds);
            return new FakeClient(_ => FakeClient.Text("Learned."));
        });
        var receipt = await learner.LearnAsync(request, CancellationToken.None);
        Assert.All(ReadEvents(request, "model-request"),
            e => Assert.Equal(900, e.GetProperty("networkTimeoutSeconds").GetInt32()));
        await new SnapshotValidator().ValidateAsync(request.StagingPath, receipt.NewSnapshotHash, CancellationToken.None);
    }

    [Fact]
    public async Task Rejected_replacement_can_be_corrected_without_overwriting_or_repeating_prior_writes()
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync();
        string path = "/derived/" + request.Trajectory.SourceHash + "/date";
        string source = request.Fragments[0].SourceId;
        int calls = 0;
        var learner = new TrajectoryLearner(_ => new FakeClient(messages =>
        {
            calls++;
            if (calls == 1) return FakeClient.Call(path, source);
            if (calls == 2)
            {
                var response = FakeClient.Call(path, source);
                response.Messages[0].Contents.OfType<FunctionCallContent>().Single().Arguments!["replace"] = true;
                response.Messages[0].Contents.Add(FakeClient.Call(path + "-companion", source)
                    .Messages[0].Contents.OfType<FunctionCallContent>().Single());
                return response;
            }
            if (calls == 3)
            {
                Assert.Single(messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>());
                var response = FakeClient.Call(path + "-correction", source);
                response.Messages[0].Contents.Add(FakeClient.Call(path + "-companion", source)
                    .Messages[0].Contents.OfType<FunctionCallContent>().Single());
                return response;
            }
            return FakeClient.Text("Learned.");
        }));
        var receipt = await learner.LearnAsync(request, CancellationToken.None);
        Assert.Equal(4, calls);
        var intents = ReadEvents(request, "tool-intent");
        Assert.Equal([path, path + "-correction", path + "-companion"],
            intents.Select(e => e.GetProperty("arguments").GetProperty("path").GetString()));
        Assert.All(intents, e => Assert.False(e.GetProperty("arguments").TryGetProperty("replace", out var flag) && flag.GetBoolean()));
        var repair = Assert.Single(ReadEvents(request, "tool-call-repair"));
        Assert.Equal("LEARNING_REPLACEMENT_FORBIDDEN", repair.GetProperty("reason").GetString());
        Assert.True(repair.GetProperty("retry").GetBoolean());
        await new SnapshotValidator().ValidateAsync(request.StagingPath, receipt.NewSnapshotHash, CancellationToken.None);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Replacement_rejections_share_the_two_repair_budget_with_citation_rejections(bool mixed)
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync();
        int calls = 0;
        var learner = new TrajectoryLearner(_ => new FakeClient(_ =>
        {
            calls++;
            bool citationError = mixed && calls == 2;
            var response = FakeClient.Call("/derived/" + request.Trajectory.SourceHash + "/date",
                citationError ? "bad-source" : request.Fragments[0].SourceId);
            if (!citationError) response.Messages[0].Contents.OfType<FunctionCallContent>().Single().Arguments!["replace"] = true;
            return response;
        }));
        await Assert.ThrowsAsync<InvalidDataException>(() => learner.LearnAsync(request, CancellationToken.None));
        Assert.Equal(3, calls);
        Assert.Equal([true, true, false], ReadEvents(request, "tool-call-repair").Select(e => e.GetProperty("retry").GetBoolean()));
        Assert.Empty(ReadEvents(request, "tool-intent"));
        Assert.False(Directory.Exists(Path.Combine(request.StagingPath, "catalogs")));
    }

    [Fact]
    public async Task Rejected_citation_response_is_repaired_before_any_calls_dispatch()
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync();
        string prefix = "/derived/" + request.Trajectory.SourceHash + "/";
        string source = request.Fragments[0].SourceId;
        int calls = 0;
        var learner = new TrajectoryLearner(_ => new FakeClient(messages =>
        {
            calls++;
            if (calls == 1)
            {
                var response = FakeClient.Call(prefix + "first", source);
                response.Messages[0].Contents.Add(FakeClient.Call(prefix + "second", request.Trajectory.States[0].Screenshot.Sha256)
                    .Messages[0].Contents.OfType<FunctionCallContent>().Single());
                return response;
            }
            if (calls == 2)
            {
                Assert.DoesNotContain(messages.SelectMany(m => m.Contents), c => c is FunctionResultContent);
                var response = FakeClient.Call(prefix + "first", source);
                response.Messages[0].Contents.Add(FakeClient.Call(prefix + "second", source)
                    .Messages[0].Contents.OfType<FunctionCallContent>().Single());
                return response;
            }
            return FakeClient.Text("Learned.");
        }));

        var receipt = await learner.LearnAsync(request, CancellationToken.None);
        Assert.Equal(3, calls);
        Assert.Equal(2, ReadEvents(request, "tool-intent").Length);
        var repair = Assert.Single(ReadEvents(request, "tool-call-repair"));
        Assert.Equal("LEARNING_SOURCE_REFERENCE_INVALID", repair.GetProperty("reason").GetString());
        Assert.True(repair.GetProperty("retry").GetBoolean());
        Assert.Equal(3, ReadEvents(request, "model-response").Length);
        await new SnapshotValidator().ValidateAsync(request.StagingPath, receipt.NewSnapshotHash, CancellationToken.None);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Rejected_validation_response_cannot_drop_valid_companion(bool replacement, bool unrelatedRead)
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync();
        string prefix = "/derived/" + request.Trajectory.SourceHash + "/";
        string source = request.Fragments[0].SourceId;
        int calls = 0;
        var learner = new TrajectoryLearner(_ => new FakeClient(_ =>
        {
            calls++;
            if (calls == 1)
            {
                var response = FakeClient.Call(prefix + "companion", source);
                var invalid = FakeClient.Call(prefix + "invalid", replacement ? source : "invalid-source")
                    .Messages[0].Contents.OfType<FunctionCallContent>().Single();
                if (replacement) invalid.Arguments!["replace"] = true;
                response.Messages[0].Contents.Add(invalid);
                return response;
            }
            if (calls == 2)
            {
                if (!unrelatedRead) return FakeClient.Call(prefix + "corrected", source);
                return new ChatResponse(new ChatMessage(ChatRole.Assistant,
                    [new FunctionCallContent("list", "list", new Dictionary<string, object?>())]))
                    { FinishReason = ChatFinishReason.ToolCalls, ModelId = "synthetic", Usage = new() { InputTokenCount = 500, OutputTokenCount = 50 } };
            }
            return FakeClient.Text("Learned.");
        }));

        await Assert.ThrowsAsync<InvalidDataException>(() => learner.LearnAsync(request, CancellationToken.None));
        Assert.Empty(ReadEvents(request, "tool-intent"));
        Assert.False(Directory.Exists(Path.Combine(request.StagingPath, "catalogs")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Missing_companion_repair_retains_newly_validated_calls(bool omitCorrected)
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync();
        string prefix = "/derived/" + request.Trajectory.SourceHash + "/";
        string source = request.Fragments[0].SourceId;
        int calls = 0;
        var learner = new TrajectoryLearner(_ => new FakeClient(_ =>
        {
            calls++;
            if (calls == 1)
            {
                var response = FakeClient.Call(prefix + "companion", source);
                response.Messages[0].Contents.Add(FakeClient.Call(prefix + "invalid", "invalid-source")
                    .Messages[0].Contents.OfType<FunctionCallContent>().Single());
                return response;
            }
            if (calls == 2) return FakeClient.Call(prefix + "corrected", source);
            if (calls == 3)
            {
                var response = FakeClient.Call(prefix + "companion", source);
                if (!omitCorrected) response.Messages[0].Contents.Add(FakeClient.Call(prefix + "corrected", source)
                    .Messages[0].Contents.OfType<FunctionCallContent>().Single());
                return response;
            }
            return FakeClient.Text("Learned.");
        }));

        if (omitCorrected)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => learner.LearnAsync(request, CancellationToken.None));
            Assert.Empty(ReadEvents(request, "tool-intent"));
            Assert.False(Directory.Exists(Path.Combine(request.StagingPath, "catalogs")));
        }
        else
        {
            var receipt = await learner.LearnAsync(request, CancellationToken.None);
            Assert.Equal([prefix + "companion", prefix + "corrected"],
                ReadEvents(request, "tool-intent").Select(e => e.GetProperty("arguments").GetProperty("path").GetString()));
            Assert.Equal(2, ReadEvents(request, "tool-call-repair").Length);
            await new SnapshotValidator().ValidateAsync(request.StagingPath, receipt.NewSnapshotHash, CancellationToken.None);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Rejected_write_requires_a_valid_write_before_acknowledgment(bool replacement, bool correctWrite)
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync();
        string prefix = "/derived/" + request.Trajectory.SourceHash + "/";
        string source = request.Fragments[0].SourceId;
        int calls = 0;
        var learner = new TrajectoryLearner(_ => new FakeClient(_ =>
        {
            calls++;
            if (calls == 1)
            {
                var response = FakeClient.Call(prefix + "invalid", replacement ? source : "invalid-source");
                if (replacement) response.Messages[0].Contents.OfType<FunctionCallContent>().Single().Arguments!["replace"] = true;
                return response;
            }
            if (calls == 2)
            {
                if (correctWrite) return FakeClient.Call(prefix + "corrected", source);
                return new ChatResponse(new ChatMessage(ChatRole.Assistant,
                    [new FunctionCallContent("list", "list", new Dictionary<string, object?>())]))
                    { FinishReason = ChatFinishReason.ToolCalls, ModelId = "synthetic", Usage = new() { InputTokenCount = 500, OutputTokenCount = 50 } };
            }
            return FakeClient.Text("Learned.");
        }));

        if (correctWrite)
        {
            var receipt = await learner.LearnAsync(request, CancellationToken.None);
            Assert.Equal(prefix + "corrected", Assert.Single(ReadEvents(request, "tool-intent"))
                .GetProperty("arguments").GetProperty("path").GetString());
            Assert.Single(ReadEvents(request, "tool-call-repair"));
            await new SnapshotValidator().ValidateAsync(request.StagingPath, receipt.NewSnapshotHash, CancellationToken.None);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => learner.LearnAsync(request, CancellationToken.None));
            Assert.Empty(ReadEvents(request, "tool-intent"));
            Assert.False(Directory.Exists(Path.Combine(request.StagingPath, "catalogs")));
        }
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task Rejected_learning_response_exhausts_two_repairs_without_writes_or_receipt()
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync();
        int calls = 0;
        var learner = new TrajectoryLearner(_ => new FakeClient(_ => {
            calls++;
            return FakeClient.Call("/derived/" + request.Trajectory.SourceHash + "/date", request.Trajectory.States[0].Screenshot.Sha256);
        }));
        await Assert.ThrowsAsync<InvalidDataException>(() => learner.LearnAsync(request, CancellationToken.None));
        Assert.Equal(3, calls);
        Assert.Equal([true, true, false], ReadEvents(request, "tool-call-repair").Select(x => x.GetProperty("retry").GetBoolean()));
        Assert.Empty(ReadEvents(request, "tool-intent"));
        Assert.False(Directory.Exists(Path.Combine(request.StagingPath, "catalogs")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Forbidden_call_after_recoverable_error_is_fatal_before_any_dispatch_or_repair(bool replacement)
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync();
        int calls = 0;
        var learner = new TrajectoryLearner(_ => new FakeClient(_ => {
            calls++;
            var response = FakeClient.Call("/derived/" + request.Trajectory.SourceHash + "/date", "bad-source");
            if (replacement) response.Messages[0].Contents.OfType<FunctionCallContent>().Single().Arguments!["replace"] = true;
            response.Messages[0].Contents.Add(new FunctionCallContent("forbidden", "forget", new Dictionary<string, object?> { ["path"] = "/source/test" }));
            return response;
        }));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => learner.LearnAsync(request, CancellationToken.None));
        Assert.Equal("LEARNING_TOOL_FORBIDDEN", error.Message);
        Assert.Equal(1, calls);
        Assert.Empty(ReadEvents(request, "tool-call-repair"));
        Assert.Empty(ReadEvents(request, "tool-intent"));
    }

    [Fact]
    public async Task Forged_citation_list_fails_before_source_seeding_or_inference()
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync();
        var message = System.Text.Json.Nodes.JsonNode.Parse(request.Batches[0].MessageText)!;
        message["citationSourceIds"] = new System.Text.Json.Nodes.JsonArray("forged");
        request = request with { Batches = [request.Batches[0] with { MessageText = message.ToJsonString() }] };
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => new TrajectoryLearner(_ => throw new InvalidOperationException("Inference must not run"))
            .LearnAsync(request, CancellationToken.None));
        Assert.Equal("LEARNING_BATCH_CITATIONS_MISMATCH", error.Message);
        Assert.Empty(new FileMemoryStore(request.Paths.Workspace).ListScoped());
    }

    [Fact]
    public async Task Citation_repair_retains_prior_committed_tool_results_without_replaying_their_writes()
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync();
        string prefix = "/derived/" + request.Trajectory.SourceHash + "/";
        string source = request.Fragments[0].SourceId;
        int calls = 0;
        var learner = new TrajectoryLearner(_ => new FakeClient(messages =>
        {
            calls++;
            if (calls == 1) return FakeClient.Call(prefix + "first", source);
            if (calls == 2) return FakeClient.Call(prefix + "second", request.Trajectory.States[0].Screenshot.Sha256);
            if (calls == 3)
            {
                Assert.Single(messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>());
                return FakeClient.Call(prefix + "second", source);
            }
            return FakeClient.Text("Learned.");
        }));
        await learner.LearnAsync(request, CancellationToken.None);
        Assert.Equal(4, calls);
        var dispatched = ReadEvents(request, "tool-intent").Select(x => x.GetProperty("arguments").GetProperty("path").GetString()
            ?? throw new InvalidDataException("Missing dispatched path.")).ToArray();
        Assert.Equal([prefix + "first", prefix + "second"], dispatched);
        Assert.Single(ReadEvents(request, "tool-call-repair"));
    }

    [Fact]
    public async Task Learning_refuses_linked_memory_directory_without_creating_external_lock()
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync();
        string outside = Path.Combine(fixture.Root, "outside");
        Directory.CreateDirectory(outside);
        string link = Path.Combine(request.Paths.Workspace, ".scrinia", "memories", "escape");
        try
        {
            var learner = new TrajectoryLearner(_ => new FakeClient(_ => {
                if (OperatingSystem.IsWindows())
                {
                    using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe") {
                        ArgumentList = { "/c", "mklink", "/J", link, outside }, CreateNoWindow = true,
                        UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true });
                    Assert.True(process!.WaitForExit(10000));
                    Assert.Equal(0, process.ExitCode);
                }
                else Directory.CreateSymbolicLink(link, outside);
                return FakeClient.Text("Learned.");
            }));
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => learner.LearnAsync(request, CancellationToken.None));
            Assert.True(Directory.Exists(link));
            Assert.Contains("Links and nonregular entries", error.Message, StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(outside, ".lock")));
            Assert.Contains("\"kind\":\"disconnected\"", File.ReadAllText(request.Paths.EventLogPath));
            Assert.False(Directory.Exists(Path.Combine(request.StagingPath, "catalogs")));
        }
        finally { if (Directory.Exists(link)) Directory.Delete(link); }
    }

    [Fact]
    public async Task Sealed_snapshot_survives_missing_reads_in_parent_scopes_and_still_detects_lock_tampering()
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync();
        int calls = 0;
        var receipt = await new TrajectoryLearner(_ => new FakeClient(_ =>
            ++calls == 1 ? FakeClient.Call("/derived/" + request.Trajectory.SourceHash + "/date",
                request.Fragments[0].SourceId) : FakeClient.Text("Learned.")))
            .LearnAsync(request, CancellationToken.None);
        var store = new FileMemoryStore(request.Paths.Workspace);
        foreach (string path in new[] { "/source/missing", "/derived/missing",
            "/source/" + request.Trajectory.SourceHash + "/missing" })
        {
            var address = MemoryAddress.Parse(path);
            Assert.Null(await store.ReadAsync(address));
            await Assert.ThrowsAsync<FileNotFoundException>(() => store.ReadArtifactAsync(address));
        }
        Assert.Equal(receipt.NewSnapshotHash, SnapshotValidator.Fingerprint(request.StagingPath));
        await new SnapshotValidator().ValidateAsync(request.StagingPath, receipt.NewSnapshotHash, CancellationToken.None);

        // Coordination files remain covered by the exact snapshot, including their contents.
        string lockPath = Path.Combine(request.Paths.Workspace, ".scrinia", "memories", "source", ".lock");
        await File.WriteAllTextAsync(lockPath, "tampered");
        await Assert.ThrowsAsync<InvalidDataException>(() => new SnapshotValidator().ValidateAsync(
            request.StagingPath, receipt.NewSnapshotHash, CancellationToken.None));
    }

    [Fact]
    public async Task Real_mcp_sources_survive_ordered_learning_and_validate_after_owned_shutdown()
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync();
        int calls = 0;
        var learner = new TrajectoryLearner(_ => new FakeClient(messages =>
        {
            calls++;
            return calls == 1 ? FakeClient.Call("/derived/" + request.Trajectory.SourceHash + "/date",
                request.Fragments[0].SourceId) : FakeClient.Text("Learned.");
        }));
        var receipt = await learner.LearnAsync(request,CancellationToken.None);
        Assert.Equal(2,calls);
        Assert.Equal(request.OperationId,receipt.CommittedOperationId);
        await new SnapshotValidator().ValidateAsync(request.StagingPath,receipt.NewSnapshotHash,CancellationToken.None);
        var catalog = Assert.Single(SourceCatalog.ReadAll(request.StagingPath));
        Assert.Equal("2026-03-04 caf\u00e9 \U0001f600",string.Concat(catalog.Fragments.Select(f=>f.Text)));
        Assert.Equal(7,catalog.Trajectory.States[0].Step);
        Assert.True(File.Exists(catalog.ResolveImage(request.StagingPath,catalog.Trajectory.States[0].Screenshot)));
        var log = File.ReadAllText(request.Paths.EventLogPath);
        Assert.Contains("\"kind\":\"disconnected\"",log);
        var store = new FileMemoryStore(request.Paths.Workspace);
        var source = request.Fragments[0];
        await store.DeleteAsync(MemoryAddress.Parse(SourceCatalog.SourcePath(request.Trajectory.SourceHash,source)));
        await Assert.ThrowsAsync<InvalidDataException>(()=>new SnapshotValidator().ValidateAsync(
            request.StagingPath,SnapshotValidator.Fingerprint(request.StagingPath),CancellationToken.None));
    }

    [Fact]
    public async Task Catalog_mismatch_never_seeds_and_cancellation_between_batches_never_returns_receipt()
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync(twoBatches:true);
        await Assert.ThrowsAsync<InvalidDataException>(()=>new TrajectoryLearner(_=>throw new InvalidOperationException("inference forbidden"))
            .LearnAsync(request with {Learning=request.Learning with {CatalogHash=new string('a',64)}},CancellationToken.None));
        Assert.Empty(new FileMemoryStore(request.Paths.Workspace).ListScoped());
        File.Delete(request.Paths.EventLogPath);
        using var cancel = new CancellationTokenSource();
        int calls=0;
        var learner = new TrajectoryLearner(_=>new FakeClient(_=> {calls++;cancel.Cancel();return FakeClient.Text("Done.");}));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>learner.LearnAsync(request,cancel.Token));
        Assert.Equal(1,calls);
        Assert.False(Directory.Exists(Path.Combine(request.StagingPath,"catalogs")));
        Assert.Contains("\"kind\":\"disconnected\"",File.ReadAllText(request.Paths.EventLogPath));
    }

    [Fact]
    public async Task Lost_source_remember_response_is_uncertain_and_never_replayed()
    {
        using var fixture=new LearningFixture();
        var request=await fixture.RequestAsync();
        var catalog=SourceCatalog.Create(request.Trajectory,request.Fragments,request.StagingPath);
        int calls=0;
        var store=new FileMemoryStore(request.Paths.Workspace);
        var function=AIFunctionFactory.Create(async (string path,string[] content,string description) => {
            calls++;
            await store.StoreAsync(new MemoryWrite(MemoryAddress.Parse(path),
                content.Select(text=>(ReadOnlyMemory<byte>)Encoding.UTF8.GetBytes(text)).ToArray(),
                new Dictionary<string,IReadOnlyList<string>>(),[],description));
            throw new IOException("Synthetic lost committed remember response");
#pragma warning disable CS0162
            return "";
#pragma warning restore CS0162
        },"remember");
        var error=await Assert.ThrowsAsync<BenchmarkFailureException>(()=>new SourceSeeder().SeedAsync(catalog,function,CancellationToken.None));
        Assert.Equal(BenchmarkFailureCode.TOOL_COMPLETION_UNCERTAIN,error.Code);
        Assert.Equal(1,calls);
        Assert.NotNull(await store.ReadAsync(MemoryAddress.Parse("/source/"+request.Trajectory.SourceHash+"/trajectory")));
    }

    [Fact]
    public async Task Each_batch_receives_its_full_request_allowance()
    {
        using var fixture=new LearningFixture();
        var request=await fixture.RequestAsync(twoBatches:true);
        int calls=0;
        var learner=new TrajectoryLearner(_=>new FakeClient(_=>{calls++;return FakeClient.Text("Done.");}));
        await Assert.ThrowsAsync<InvalidDataException>(()=>learner.LearnAsync(
            request with {Batches=[]},CancellationToken.None));
        Assert.Equal(0,calls);
        var receipt=await learner.LearnAsync(
            request with {Configuration=request.Configuration with {MaxModelRequests=1}},CancellationToken.None);
        Assert.Equal(2,calls);
        await new SnapshotValidator().ValidateAsync(request.StagingPath,receipt.NewSnapshotHash,CancellationToken.None);
    }

    [Fact]
    public async Task Each_batch_receives_its_full_deadline_when_trajectory_exceeds_one_episode()
    {
        using var fixture=new LearningFixture();
        var request=await fixture.RequestAsync(twoBatches:true);
        int calls=0;
        // Two delayed batches exceed a single episode, but each has ample headroom for
        // real MCP/process and durable-I/O work on a busy CI host. Do not block a pool
        // thread: starvation must not consume the deadline this test is measuring.
        var learner=new TrajectoryLearner(_=>new FakeClient(_=>{
            calls++;
            return FakeClient.Text("Done.");
        },TimeSpan.FromSeconds(16)));
        var receipt=await learner.LearnAsync(
            request with {Configuration=request.Configuration with {EpisodeSeconds=30}},CancellationToken.None);
        Assert.Equal(2,calls);
        await new SnapshotValidator().ValidateAsync(request.StagingPath,receipt.NewSnapshotHash,CancellationToken.None);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Underestimated_initial_usage_preserves_raw_evidence_before_rejecting_dispatch_or_recovery(bool truncated)
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync();
        string path = "/derived/" + request.Trajectory.SourceHash + "/date";
        int calls = 0;
        var learner = new TrajectoryLearner(_ => new FakeClient(_ =>
        {
            if (++calls != 1) return FakeClient.Text("Learned.");
            var response = FakeClient.Call(path, request.Fragments[0].SourceId);
            response.Messages[0].Contents.Insert(0, new TextReasoningContent("I should preserve the dated source fact."));
            var call = response.Messages[0].Contents.OfType<FunctionCallContent>().Single();
            call.RawRepresentation = OpenAI.Chat.ChatToolCall.CreateFunctionToolCall("write", "remember",
                BinaryData.FromString("{\"content\":["));
            call.Exception = new JsonException("Unterminated content array.");
            response.Usage = new() { InputTokenCount = 501, OutputTokenCount = 50 };
            if (truncated) response.FinishReason = ChatFinishReason.Length;
            return response;
        }));

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => learner.LearnAsync(request, CancellationToken.None));

        Assert.Equal("LEARNING_TOKEN_ACCOUNTING_UNDERESTIMATED", error.Message);
        Assert.Equal(1, calls);
        Assert.Null(await new FileMemoryStore(request.Paths.Workspace).ReadAsync(MemoryAddress.Parse(path)));
        Assert.False(Directory.Exists(Path.Combine(request.StagingPath, "catalogs")));
        var accounting = Assert.Single(BudgetEvents(request));
        Assert.Equal(500, accounting.GetProperty("inputTokenBound").GetInt64());
        Assert.Equal(501, accounting.GetProperty("reportedInputTokens").GetInt64());
        Assert.Equal("LEARNING_TOKEN_ACCOUNTING_UNDERESTIMATED", accounting.GetProperty("status").GetString());
        var raw = Assert.Single(ReadEvents(request, "model-response"));
        var contents = raw.GetProperty("messages")[0].GetProperty("content").EnumerateArray().ToArray();
        Assert.Equal("I should preserve the dated source fact.", contents[0].GetProperty("text").GetString());
        Assert.Equal("{\"content\":[", contents[1].GetProperty("rawArguments").GetString());
        Assert.Equal("System.Text.Json.JsonException", contents[1].GetProperty("parseError").GetProperty("type").GetString());
        Assert.Equal("Unterminated content array.", contents[1].GetProperty("parseError").GetProperty("message").GetString());
        Assert.DoesNotContain(ReadEvents(request, "tool-intent"), data => data.GetProperty("arguments").GetProperty("path").GetString() == path);
        Assert.Empty(ReadEvents(request, "truncated-tool-call"));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(null, 50L)]
    [InlineData(-1L, 50L)]
    [InlineData(500L, -1L)]
    public async Task Missing_or_invalid_usage_rejects_response_before_remember_dispatch(long? inputTokens, long? outputTokens)
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync();
        string path = "/derived/" + request.Trajectory.SourceHash + "/date";
        int calls = 0;
        var learner = new TrajectoryLearner(_ => new FakeClient(_ =>
        {
            if (++calls != 1) return FakeClient.Text("Learned.");
            var response = FakeClient.Call(path, request.Fragments[0].SourceId);
            response.Usage = inputTokens is null && outputTokens is null ? null
                : new() { InputTokenCount = inputTokens, OutputTokenCount = outputTokens };
            return response;
        }));

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => learner.LearnAsync(request, CancellationToken.None));

        Assert.Equal("LEARNING_TOKEN_ACCOUNTING_INVALID", error.Message);
        Assert.Equal(1, calls);
        Assert.Null(await new FileMemoryStore(request.Paths.Workspace).ReadAsync(MemoryAddress.Parse(path)));
        Assert.Equal("LEARNING_TOKEN_ACCOUNTING_INVALID", Assert.Single(BudgetEvents(request)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Underestimated_continuation_usage_preserves_prior_write_but_never_dispatches_new_write()
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync();
        string prefix = "/derived/" + request.Trajectory.SourceHash;
        int calls = 0;
        var learner = new TrajectoryLearner(_ => new FakeClient(_ =>
        {
            calls++;
            if (calls > 2) return FakeClient.Text("Learned.");
            var response = FakeClient.Call(prefix + (calls == 1 ? "/first" : "/second"), request.Fragments[0].SourceId);
            response.Usage = new() { InputTokenCount = calls == 1 ? 500 : 20000, OutputTokenCount = 50 };
            return response;
        }));

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => learner.LearnAsync(request, CancellationToken.None));

        Assert.Equal("LEARNING_TOKEN_ACCOUNTING_UNDERESTIMATED", error.Message);
        Assert.Equal(2, calls);
        var store = new FileMemoryStore(request.Paths.Workspace);
        Assert.NotNull(await store.ReadAsync(MemoryAddress.Parse(prefix + "/first")));
        Assert.Null(await store.ReadAsync(MemoryAddress.Parse(prefix + "/second")));
        Assert.False(Directory.Exists(Path.Combine(request.StagingPath, "catalogs")));
        Assert.Collection(BudgetEvents(request),
            first => Assert.Equal("accepted", first.GetProperty("status").GetString()),
            second => {
                Assert.Equal(20000, second.GetProperty("reportedInputTokens").GetInt64());
                Assert.Equal("LEARNING_TOKEN_ACCOUNTING_UNDERESTIMATED", second.GetProperty("status").GetString());
            });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Verified_prefix_usage_bounds_only_new_history_and_still_rejects_excess_growth(bool excessGrowth)
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync();
        request = request with { Learning = request.Learning with { ServedContextTokens = 262144 } };
        int calls = 0;
        var learner = new TrajectoryLearner(_ => new FakeClient(_ =>
        {
            calls++;
            if (calls == 3) return FakeClient.Text("Learned.");
            var response = FakeClient.Call("/derived/" + request.Trajectory.SourceHash + "/note-" + calls,
                request.Fragments[0].SourceId);
            response.Messages[0].Contents.Insert(0,
                new TextReasoningContent(new string('r', calls == 2 && excessGrowth ? 50000 : 22000)));
            response.Usage = new() { InputTokenCount = calls == 1 ? 500 : 12000, OutputTokenCount = 8000 };
            return response;
        }));

        if (excessGrowth)
        {
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => learner.LearnAsync(request, CancellationToken.None));
            Assert.Equal("LEARNING_CONTEXT_BUDGET_EXHAUSTED", error.Message);
            Assert.Equal(2, calls);
            Assert.Equal("context_exhausted", BudgetEvents(request)[^1].GetProperty("status").GetString());
        }
        else
        {
            var receipt = await learner.LearnAsync(request, CancellationToken.None);
            Assert.Equal(3, calls);
            await new SnapshotValidator().ValidateAsync(request.StagingPath, receipt.NewSnapshotHash, CancellationToken.None);
            var budgets = BudgetEvents(request);
            Assert.All(budgets, budget => Assert.Equal("accepted", budget.GetProperty("status").GetString()));
            Assert.Equal(500, budgets[1].GetProperty("baselineInputTokens").GetInt64());
            Assert.Equal(12000, budgets[2].GetProperty("baselineInputTokens").GetInt64());
            Assert.Equal("verified-prefix-usage", budgets[2].GetProperty("boundSource").GetString());
            Assert.NotNull(await new FileMemoryStore(request.Paths.Workspace).ReadAsync(
                MemoryAddress.Parse("/derived/" + request.Trajectory.SourceHash + "/note-2")));
        }
    }

    [Fact]
    public async Task Changed_history_cannot_reuse_a_verified_prefix_token_count()
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync();
        int calls = 0;
        var learner = new TrajectoryLearner(_ => new FakeClient(messages =>
        {
            calls++;
            if (calls > 1) return FakeClient.Text("Learned.");
            var user = messages.Single(m => m.Role == ChatRole.User);
            user.Contents.OfType<TextContent>().Single().Text = "Different source with the same request identity";
            return FakeClient.Call("/derived/" + request.Trajectory.SourceHash + "/date", request.Fragments[0].SourceId);
        }));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => learner.LearnAsync(request, CancellationToken.None));
        Assert.Equal("LEARNING_HISTORY_CHANGED", error.Message);
        Assert.Equal(1, calls);
        Assert.False(Directory.Exists(Path.Combine(request.StagingPath, "catalogs")));
    }

    [Fact]
    public async Task Learning_continues_after_reasoning_exceeds_initial_batch_budget()
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync();
        request = request with { Learning = request.Learning with { ServedContextTokens = 262144 } };
        int calls = 0;
        var learner = new TrajectoryLearner(_ => new FakeClient(messages =>
        {
            calls++;
            if (calls == 1)
            {
                var response = FakeClient.Call("/derived/" + request.Trajectory.SourceHash + "/date",
                    request.Fragments[0].SourceId);
                response.Messages[0].Contents.Insert(0, new TextReasoningContent(new string('r', 4216)));
                return response;
            }
            Assert.Contains(messages.SelectMany(message => message.Contents), content => content is FunctionResultContent);
            var priorAssistant = Assert.Single(messages, message => message.Role == ChatRole.Assistant);
            var native = Assert.IsType<OpenAI.Chat.AssistantChatMessage>(priorAssistant.RawRepresentation);
#pragma warning disable SCME0001
            Assert.Equal(new string('r', 4216), native.Patch.GetString("$.reasoning_content"u8));
#pragma warning restore SCME0001
            var completion = FakeClient.Text("Learned.");
            completion.Usage = new() { InputTokenCount = 6000, OutputTokenCount = 10 };
            return completion;
        }));

        var receipt = await learner.LearnAsync(request, CancellationToken.None);

        Assert.Equal(2, calls);
        Assert.NotNull(await new FileMemoryStore(request.Paths.Workspace).ReadAsync(
            MemoryAddress.Parse("/derived/" + request.Trajectory.SourceHash + "/date")));
        await new SnapshotValidator().ValidateAsync(request.StagingPath, receipt.NewSnapshotHash, CancellationToken.None);
        var budgets = BudgetEvents(request);
        Assert.Equal(2, budgets.Length);
        Assert.All(budgets, budget => {
            Assert.Equal("accepted", budget.GetProperty("status").GetString());
            Assert.Equal(262144, budget.GetProperty("servedContextTokens").GetInt64());
            Assert.Equal(16384, budget.GetProperty("outputTokenReserve").GetInt64());
        });
        Assert.True(budgets[1].GetProperty("inputTokenBound").GetInt64() > 24576);
        Assert.Equal(6000, budgets[1].GetProperty("reportedInputTokens").GetInt64());
    }

    [Theory]
    [InlineData(8192)]
    [InlineData(16384)]
    public async Task Dynamic_context_growth_reserves_configured_output_before_another_provider_request(int outputTokens)
    {
        using var next=new LearningFixture();
        var growth=await next.RequestAsync();
        int calls=0;
        var bounded=new TrajectoryLearner(_=>new FakeClient(_=>{
            calls++;
            var response = FakeClient.Call("/derived/"+growth.Trajectory.SourceHash+"/date",growth.Fragments[0].SourceId);
            response.Usage = new() { InputTokenCount = 24500, OutputTokenCount = 50 };
            return response;
        }));
        var error = await Assert.ThrowsAsync<InvalidDataException>(()=>bounded.LearnAsync(growth with {
            Configuration = growth.Configuration with { MaxOutputTokens = outputTokens },
            Learning = growth.Learning with { ServedContextTokens = 24576 + outputTokens },
            Batches=[growth.Batches[0] with {InputTokens=24500}]},CancellationToken.None));
        Assert.Equal("LEARNING_CONTEXT_BUDGET_EXHAUSTED", error.Message);
        Assert.Equal(1,calls); // The second request is stopped before the provider is invoked.
    }

    [Fact]
    public async Task New_image_in_continuation_fails_closed_before_another_provider_request()
    {
        using var fixture = new LearningFixture();
        var request = await fixture.RequestAsync();
        int calls = 0;
        var learner = new TrajectoryLearner(_ => new FakeClient(_ =>
        {
            calls++;
            var response = FakeClient.Call("/derived/" + request.Trajectory.SourceHash + "/date",
                request.Fragments[0].SourceId);
            response.Messages[0].Contents.Insert(0, new DataContent(new byte[] { 1, 2, 3 }, "image/png"));
            return response;
        }));

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => learner.LearnAsync(request, CancellationToken.None));

        Assert.Equal("LEARNING_UNACCOUNTED_CONTENT", error.Message);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Dotnet_string_catalog_escaping_matches_python_vector()
    {
        string value = new(new[] {'\'','+','<','>','&',(char)96,'"', '\u00e9'});
        Assert.Equal("\"\\u0027\\u002B\\u003C\\u003E\\u0026\\u0060\\u0022\\u00E9\"",
            JsonSerializer.Serialize(value,WorkerJsonContext.Default.String));
    }

    private sealed class FakeClient(Func<IEnumerable<ChatMessage>,ChatResponse> response,TimeSpan delay=default) : IChatClient
    {
        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,ChatOptions? options=null,CancellationToken cancellationToken=default)
        {
            if (delay > TimeSpan.Zero) await Task.Delay(delay,cancellationToken);
            return response(messages);
        }
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,ChatOptions? options=null,CancellationToken cancellationToken=default)
            => throw new NotSupportedException();
        public object? GetService(Type type,object? key=null) => null;
        public void Dispose() { }
        public static ChatResponse Text(string text) => new(new ChatMessage(ChatRole.Assistant,text)) {FinishReason=ChatFinishReason.Stop,ModelId="synthetic",Usage=new(){InputTokenCount=500,OutputTokenCount=10}};
        public static ChatResponse Call(string path,string source) => new(new ChatMessage(ChatRole.Assistant,
            [new FunctionCallContent("write","remember",new Dictionary<string,object?> {
                ["path"]=path,["description"]="Synthetic source date",
                ["content"]=JsonDocument.Parse("[\"The source date is 2026-03-04.\"]").RootElement,
                ["attributes"]=JsonDocument.Parse("{\"source\":[\""+source+"\"]}").RootElement })]))
            {FinishReason=ChatFinishReason.ToolCalls,ModelId="synthetic",Usage=new(){InputTokenCount=500,OutputTokenCount=50}};
    }

    private static JsonElement[] BudgetEvents(LearnRequest request) => ReadEvents(request, "learning-token-budget");

    private static JsonElement[] ReadEvents(LearnRequest request, string kind)
    {
        List<JsonElement> budgets = [];
        foreach (var line in File.ReadLines(request.Paths.EventLogPath))
        {
            using var document = JsonDocument.Parse(line);
            if (document.RootElement.GetProperty("kind").GetString() == kind)
                budgets.Add(document.RootElement.GetProperty("data").Clone());
        }
        return budgets.ToArray();
    }

    internal sealed class LearningFixture : IDisposable
    {
        public string Root {get;} = Path.Combine(Path.GetTempPath(),"scrinia-v2-"+Guid.NewGuid().ToString("N"));
        public void Dispose() {if (Directory.Exists(Root)) Directory.Delete(Root,true);}
        public async Task<LearnRequest> RequestAsync(bool twoBatches=false, bool longData=false)
        {
            var stage=Path.Combine(Root,"generations",Guid.NewGuid().ToString("N"));
            var workspace=Path.Combine(stage,"workspace");var home=Path.Combine(stage,"home");
            Directory.CreateDirectory(workspace);Directory.CreateDirectory(home);
            Directory.CreateDirectory(Path.Combine(stage,"sources"));
            var bytes=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aSfoAAAAASUVORK5CYII=");
            var imagePath=Path.Combine(stage,"sources","synthetic.png"); File.WriteAllBytes(imagePath,bytes);
            var image=new ImageReference {Path=imagePath,Sha256=SourceCatalog.Hash(bytes),MediaType="image/png",ByteLength=bytes.Length};
            var hash=new string('d',64);var text="2026-03-04 caf\u00e9 \U0001f600";
            if (longData) text = string.Concat(Enumerable.Repeat(" original source.",600));
            string[] parts=twoBatches ? ["2026-03-04 ","caf\u00e9 \U0001f600"] : [text];
            int offset=0;
            var fragments=parts.Select((part,index)=> {
                int start=offset;offset+=Encoding.UTF8.GetByteCount(part);
                return new SourceFragment {SourceId=SourceCatalog.SourceId(hash,0,index),StateIndex=0,FragmentIndex=index,StartByte=start,EndByte=offset,Text=part,TextHash=SourceCatalog.Hash(Encoding.UTF8.GetBytes(part))};
            }).ToArray();
            var metadata = longData ? string.Concat(Enumerable.Repeat("ÃƒÂ°Ã…Â¸Ã‹Å“Ã¢â€šÂ¬\"\\\r\n",2000)) : "";
            var state=new TrajectoryState {StateIndex=0,Step=7,Url="https://synthetic.invalid/"+(longData?new string('u',10000):""),Action="click"+metadata,Thoughts="source thoughts"+metadata,Text=text,Screenshot=image};
            var trajectory=new TrajectoryManifest {Id="synthetic",Goal="goal",Outcome=null,StartUrl=state.Url,Actions=["click"],SourceHash=hash,States=[state],OriginalJson=JsonSerializer.Serialize(new {date="2026-03-04",metadata})};
            hash=SourceCatalog.LogicalHash(trajectory);
            trajectory=trajectory with {SourceHash=hash};
            fragments=fragments.Select(f=>f with {SourceId=SourceCatalog.SourceId(hash,f.StateIndex,f.FragmentIndex)}).ToArray();
            var executable=Path.Combine(AppContext.BaseDirectory,"scrinia-payload",OperatingSystem.IsWindows()?"scri.exe":"scri");
            var settings=new ScriniaSettings(Path.GetDirectoryName(executable)!,executable,[],[],null);
            var paths=new AttemptPaths(Root,workspace,home,Path.Combine(Root,"catalog.jsonl"));
            string catalogHash,catalog;
            await using (var events=new NullEvents())
            await using (var session=await ScriniaMcpSession.OpenAsync(settings,paths,events,CancellationToken.None)) {
                catalogHash=session.CatalogHash;
                catalog=JsonSerializer.Serialize(session.Tools.OrderBy(t=>t.Name,StringComparer.Ordinal).Select(t=>t.ProtocolTool).ToArray(),WorkerJsonContext.Default.ToolArray);
            }
            var batches=fragments.Select(f=>new PreparedBatch {
                SourceIds=[f.SourceId],Images=[image],InputTokens=500,
                MessageText=JsonSerializer.SerializeToElement(new {trajectoryId=trajectory.Id,trajectorySourceHash=hash,
                    goal=trajectory.Goal,outcome=(string?)null,startUrl=trajectory.StartUrl,citationSourceIds=new[]{f.SourceId},
                    fragments=new[]{new {sourceId=f.SourceId,stateIndex=0,fragmentIndex=f.FragmentIndex,startByte=f.StartByte,endByte=f.EndByte,
                    text=f.Text,textHash=f.TextHash,step=7,url=state.Url,action=state.Action,thoughts=state.Thoughts,screenshotSha256=image.Sha256}}}).GetRawText()
            }).ToArray();
            return new LearnRequest {Version=1,Operation="learn",OperationId=Guid.NewGuid().ToString("N"),
                Paths=new OwnedPaths {Root=Root,Workspace=workspace,Home=home,EventLogPath=Path.Combine(Root,"events","learn.jsonl")},
                Configuration=new ControllerConfiguration {Endpoint="http://localhost:1/v1",Model="synthetic",ApiKeyEnvironmentVariable="SYNTHETIC_TEST_KEY",
                    Temperature=0.6,TopP=0.95,TopK=20,Thinking=true,MaxOutputTokens=16384,NetworkTimeoutSeconds=180,EpisodeSeconds=300,MaxModelRequests=40,MaxAttempts=5},
                Trajectory=trajectory,PriorSnapshotPath=null,StagingPath=stage,PreviousFingerprint=null,Fragments=fragments,Batches=batches,
                Learning=new LearningConfiguration {Executable=executable,PrefixArguments=[],ToolCatalogJson=catalog,CatalogHash=catalogHash,
                    InstructionsHash=SourceCatalog.Hash(Encoding.UTF8.GetBytes(LearningInstructions.Text)),ProcessorRevision="c202236235762e1c871ad0ccb60c8ee5ba337b9a",
                    InputTokenLimit=24576,FragmentTokenLimit=4096,ImageLimit=4,ServedContextTokens=65536}};
        }
    }
    private sealed class NullEvents : IRunEvents
    {
        public ValueTask WriteAsync(string phase,string kind,JsonElement data,CancellationToken ct)=>ValueTask.CompletedTask;
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
    }
}
