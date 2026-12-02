using FluentAssertions;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Scrinia.Core;
using Scrinia.Core.Models;
using Scrinia.Plugin.Abstractions;
using Scrinia.Services;

namespace Scrinia.Tests;

public sealed class MultiMemoryTransactionRecoveryTests
{
    [Fact]
    public async Task TransactionJournal_PreRenameFixtureRoundTripsAndRecovers()
    {
        const string scope = "local:notes";
        using var store = CreateStore();
        string directory = store.GetStoreDirForScope(scope);
        Directory.CreateDirectory(directory);
        string journalPath = MultiMemoryTransactionRecordCodec.GetPath(directory);
        Path.GetFileName(journalPath).Should().Be(".multi-memory-transaction.json");
        byte[] fixture = await File.ReadAllBytesAsync(ParticipantJournalFixturePath());

        await File.WriteAllBytesAsync(journalPath, fixture);
        var record = MultiMemoryTransactionRecordCodec.Read(directory, scope);

        record.Format.Should().Be("scrinia.multi-memory-transaction");
        record.Version.Should().Be(1);
        record.State.Should().Be(MultiMemoryTransactionState.Prepared);
        record.TransactionalParticipants.Should().ContainSingle().Which.ParticipantIdentity.Should().Be("prepared-plugin");
        record.RejectedTransactionalParticipants.Should().ContainSingle().Which.ParticipantIdentity.Should().Be("rejected-plugin");
        MultiMemoryTransactionRecordCodec.Serialize(record).Should().Equal(fixture);

        // Recovery requires matching evidence for the ordinary memory participant.
        Action recover = () => store.LoadIndex(scope);
        var refusal = recover.Should().Throw<RestoreRecoveryException>().Which;
        refusal.JournalPath.Should().Be(journalPath);
        refusal.DiscoveryBlock.Should().NotBeNull();
        refusal.DiscoveryBlock!.Reason.Should().Be(RecoveryBlockReason.Ambiguous);
        refusal.DiscoveryBlock.OperationId.Should().Be("tx-fixture-v1");
        (await File.ReadAllBytesAsync(journalPath)).Should().Equal(fixture);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MixedStockReplayPreservesIdentityAndReturnsTypedResult(bool committed)
    {
        using var store = CreateStore();
        string directory = Directory.CreateDirectory(store.GetStoreDirForScope("local:notes")).FullName;
        string path = MultiMemoryTransactionRecordCodec.GetPath(directory);
        string fixture = File.ReadAllText(ParticipantJournalFixturePath());
        if (committed) fixture = fixture.Replace("\"prepared\"", "\"committed\"", StringComparison.Ordinal);
        File.WriteAllText(path, fixture);
        var participant = new StoredParticipant { Committed = committed };
        var coordinator = new MultiMemoryTransactionCoordinator(store,
            (_, _, _) => Task.FromResult<IMultiMemoryParticipantAdapter>(new RecoveryTestAdapter("a", "op-a")),
            new TransactionalParticipantAdapterFactory([participant]));
        var result = await coordinator.RecoverAsync("local:notes");
        result.Outcome.Should().Be(committed ? MultiMemoryOutcome.Committed : MultiMemoryOutcome.RecoveryRequired);
        result.Participants.Should().ContainSingle().Which.Subject.Should().Be("a");
        result.TransactionalParticipants.Should().ContainSingle().Which.EvidencePath.Should().Be("evidence/prepared");
        result.NonAdmittedParticipants.Should().ContainSingle().Which.ParticipantIdentity.Should().Be("rejected-plugin");
        participant.Addresses.Should().OnlyContain(address => address == "/notes/prepared");
        participant.Addresses.Should().NotBeEmpty();
        participant.RolledBack.Should().Be(!committed);
        participant.Committed.Should().Be(committed);
        File.Exists(path).Should().Be(!committed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreparedRollbackUsesAnObservedStateTransition(bool fail)
    {
        using var store = CreateStore();
        string dir = Directory.CreateDirectory(store.GetStoreDirForScope("local:notes")).FullName;
        string journal = MultiMemoryTransactionRecordCodec.GetPath(dir);
        File.Copy(ParticipantJournalFixturePath(), journal);
        string ordinary = Path.Combine(dir, "a.nmp2");
        byte[] body = System.Text.Encoding.UTF8.GetBytes(Core.Encoding.Nmp2ChunkedEncoder.Encode("original"));
        File.WriteAllBytes(ordinary, body);
        var plugin = new StoredParticipant { FailRollback = fail };
        var coordinator = new MultiMemoryTransactionCoordinator(store,
            (_, _, _) => Task.FromResult<IMultiMemoryParticipantAdapter>(new RecoveryTestAdapter("a", "op-a")),
            new ObservingFactory(plugin));
        var result = await coordinator.RecoverAsync("local:notes");
        result.Outcome.Should().Be(fail ? MultiMemoryOutcome.RecoveryRequired : MultiMemoryOutcome.RolledBack);
        result.Participants.Should().ContainSingle().Which.Subject.Should().Be("a");
        var outcome = result.TransactionalParticipants.Should().ContainSingle().Which;
        outcome.ParticipantIdentity.Should().Be("prepared-plugin");
        outcome.RolledBack.Should().Be(!fail);
        outcome.EvidencePath.Should().Be("evidence/prepared");
        plugin.Addresses.Should().Equal("/notes/prepared");
        plugin.RolledBack.Should().Be(!fail);
        File.Exists(journal).Should().Be(fail);
        File.ReadAllBytes(ordinary).Should().Equal(body);
    }

    [Theory]
    [InlineData("evidence/prepared")]
    [InlineData("evidence/rollback-detail")]
    public async Task AmbiguousCallbackRetainsCurrentEvidence(string reference)
    {
        using var store = CreateStore();
        string dir = Directory.CreateDirectory(store.GetStoreDirForScope("local:notes")).FullName;
        string journal = MultiMemoryTransactionRecordCodec.GetPath(dir);
        File.Copy(ParticipantJournalFixturePath(), journal);
        var plugin = new StoredParticipant { RollbackEvidence = reference };
        var coordinator = new MultiMemoryTransactionCoordinator(store,
            (_, m, _) => Task.FromResult<IMultiMemoryParticipantAdapter>(new RecoveryTestAdapter(m.Subject, m.OperationId)),
            new TransactionalParticipantAdapterFactory([plugin]));
        var result = await coordinator.RecoverAsync("local:notes");
        Assert.Equal(MultiMemoryOutcome.RecoveryRequired, result.Outcome);
        var outcome = Assert.Single(result.TransactionalParticipants);
        Assert.Equal(reference, outcome.EvidencePath);
        Assert.Equal(TransactionalParticipantLifecycleState.Ambiguous, outcome.LifecycleState);
        var reopened = MultiMemoryTransactionRecordCodec.Read(dir, "local:notes");
        var state = Assert.Single(reopened.TransactionalParticipants!);
        Assert.Equal("prepared-plugin", state.ParticipantIdentity);
        Assert.Equal("op-prepared", state.OperationId);
        Assert.Equal("/notes/prepared", state.Address);
        Assert.Equal(reference, state.EvidenceReference);
        Assert.Equal("journal", state.EvidenceKind);
        Assert.Equal("v1", state.EvidenceVersion);
        Assert.True(state.Ambiguous);
        Assert.Equal(TransactionalQuarantineState.Quarantined, state.QuarantineState);
        Assert.False(MultiMemoryTransactionRecordCodec.HasCompleteProof(reopened));
        Assert.Contains(reference, File.ReadAllText(journal));
        byte[] before = File.ReadAllBytes(journal);
        Assert.Equal(MultiMemoryOutcome.RecoveryRequired, (await coordinator.RecoverAsync("local:notes")).Outcome);
        Assert.Equal(before, File.ReadAllBytes(journal));
        Assert.Equal(["/notes/prepared"], plugin.Addresses);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingAndMalformedParticipantEvidenceProtectJournal(bool malformed)
    {
        using var store = CreateStore();
        string dir = Directory.CreateDirectory(store.GetStoreDirForScope("local:notes")).FullName;
        string path = MultiMemoryTransactionRecordCodec.GetPath(dir);
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllBytes(ParticipantJournalFixturePath()))!;
        var state = json["transactionalParticipants"]![0]!;
        state["evidenceReference"] = malformed ? "../outside" : null;
        if (!malformed) { state["evidenceKind"] = null; state["evidenceVersion"] = null; }
        File.WriteAllText(path, json.ToJsonString());
        var plugin = new StoredParticipant();
        var result = await new MultiMemoryTransactionCoordinator(store,
            (_, _, _) => Task.FromResult<IMultiMemoryParticipantAdapter>(new RecoveryTestAdapter("a", "op-a")),
            new TransactionalParticipantAdapterFactory([plugin])).RecoverAsync("local:notes");
        result.Outcome.Should().Be(MultiMemoryOutcome.RecoveryRequired);
        plugin.Addresses.Should().BeEmpty();
        File.Exists(path).Should().BeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MixedCommittedReplayRetriesPublicationOrCleanup(bool cleanup)
    {
        using var store = CreateStore();
        string dir = Directory.CreateDirectory(store.GetStoreDirForScope("local:notes")).FullName;
        string path = MultiMemoryTransactionRecordCodec.GetPath(dir);
        File.WriteAllText(path, File.ReadAllText(ParticipantJournalFixturePath()).Replace("\"prepared\"", "\"committed\"", StringComparison.Ordinal));
        var plugin = new StoredParticipant { Committed = true };
        var coordinator = new MultiMemoryTransactionCoordinator(store,
            (_, _, _) => Task.FromResult<IMultiMemoryParticipantAdapter>(new RecoveryTestAdapter("a", "op-a")),
            new TransactionalParticipantAdapterFactory([plugin]));
        var stop = cleanup ? MultiMemoryTransactionTransition.RecordDeleted : MultiMemoryTransactionTransition.CompletionProofPublished;
        var previous = MultiMemoryTransactionCoordinator.FailureInjector.Value;
        MultiMemoryTransactionCoordinator.FailureInjector.Value = (transition, _) => transition == stop ? new IOException("pause") : null;
        try
        {
            var result = await coordinator.RecoverAsync("local:notes");
            result.Outcome.Should().Be(cleanup ? MultiMemoryOutcome.CommittedCleanupPending : MultiMemoryOutcome.RecoveryRequired);
            var retained = MultiMemoryTransactionRecordCodec.Read(dir, "local:notes");
            retained.State.Should().Be(MultiMemoryTransactionState.Committed);
            if (cleanup) retained.CompletedParticipants!.Select(tuple => tuple.Subject).Should().Equal("a", "/notes/prepared");
            else retained.CompletedParticipants.Should().BeNull();
        }
        finally { MultiMemoryTransactionCoordinator.FailureInjector.Value = previous; }
        var finished = await coordinator.RecoverAsync("local:notes");
        finished.Outcome.Should().Be(MultiMemoryOutcome.Committed);
        plugin.Committed.Should().BeTrue();
        plugin.RolledBack.Should().BeFalse();
        plugin.Addresses.Should().OnlyContain(address => address == "/notes/prepared");
        File.Exists(path).Should().BeFalse();
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("forged-subject")]
    [InlineData("forged-kind")]
    [InlineData("forged-evidence")]
    [InlineData("rejected")]
    [InlineData("wrong-scope")]
    [InlineData("prepared")]
    public void CompletionProofRequiresEveryExactAdmittedIdentity(string scenario)
    {
        using var store = CreateStore();
        string dir = Directory.CreateDirectory(store.GetStoreDirForScope("local:notes")).FullName;
        string path = MultiMemoryTransactionRecordCodec.GetPath(dir);
        string fixture = File.ReadAllText(ParticipantJournalFixturePath()).Replace("\"prepared\"", "\"committed\"", StringComparison.Ordinal);
        if (scenario == "wrong-scope") fixture = fixture.Replace("/notes/prepared", "/other/prepared", StringComparison.Ordinal);
        if (scenario == "prepared") fixture = fixture.Replace("\"lifecycleState\":\"committed\"", "\"lifecycleState\":\"prepared\"", StringComparison.Ordinal);
        File.WriteAllText(path, fixture);
        var record = MultiMemoryTransactionRecordCodec.Read(dir, "local:notes");
        var proofs = new List<MultiMemoryParticipantCompletion> { new("a", "op-a", "memory", "notes/evidence") };
        var transactional = new MultiMemoryParticipantCompletion(
            scenario switch { "forged-subject" => "/notes/other", "rejected" => "/notes/rejected", "wrong-scope" => "/other/prepared", _ => "/notes/prepared" },
            scenario == "rejected" ? "op-rejected" : "op-prepared", scenario == "forged-kind" ? "other" : "memory",
            scenario == "forged-evidence" ? "evidence/other" : "evidence/prepared");
        if (scenario != "missing") proofs.Add(transactional);
        if (scenario == "duplicate") proofs.Add(transactional);
        var proof = MultiMemoryTransactionRecordCodec.WithCompletionProof(record, proofs, record.UpdatedAt);
        if (scenario == "valid")
        {
            byte[] bytes = MultiMemoryTransactionRecordCodec.Serialize(proof);
            MultiMemoryTransactionRecordCodec.ParseVerifiedRecord(bytes, "local:notes", path, dir).CompletedParticipants.Should().BeEquivalentTo(proofs);
        }
        else
        {
            var failure = Assert.Throws<MultiMemoryTransactionRecordException>(() => MultiMemoryTransactionRecordCodec.Serialize(proof));
            failure.Failure.Should().Be(MultiMemoryFailure.Inconsistent);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacySubsetRequiresReverificationBeforeFullPublication(bool rejected)
    {
        using var store = CreateStore();
        const string scope = "local:notes";
        string dir = Directory.CreateDirectory(store.GetStoreDirForScope(scope)).FullName;
        string journal = MultiMemoryTransactionRecordCodec.GetPath(dir);
        byte[] bytes = File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(ParticipantJournalFixturePath())!, "transaction-partial-v1.json"));
        Assert.Equal("CE413B4748CD7D2A13B2418AB360E9A4B44029713600F03941162D3D5DFD752B", Convert.ToHexString(SHA256.HashData(bytes)));
        if (rejected)
        {
            var subset = System.Text.Json.Nodes.JsonNode.Parse(bytes)!;
            var mixed = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllBytes(ParticipantJournalFixturePath()))!;
            subset["rejectedTransactionalParticipants"] = mixed["rejectedTransactionalParticipants"]!.DeepClone();
            bytes = System.Text.Encoding.UTF8.GetBytes(subset.ToJsonString());
        }
        File.WriteAllBytes(journal, bytes);
        var record = MultiMemoryTransactionRecordCodec.Read(dir, scope);
        Assert.Single(record.CompletedParticipants!);
        Assert.False(new TransactionMaintenanceAdapter().Project(record, scope).IsTerminalAndVerified);
        Assert.Throws<MultiMemoryTransactionRecordException>(() => MultiMemoryTransactionRecordCodec.Serialize(record));
        Assert.Throws<RestoreRecoveryException>(() => store.LoadIndex(scope));
        Assert.Equal(bytes, File.ReadAllBytes(journal));

        var adapters = new List<RecoveryTestAdapter>();
        var coordinator = new MultiMemoryTransactionCoordinator(store, (_, m, _) =>
        {
            var adapter = new RecoveryTestAdapter(m.Subject, m.OperationId);
            adapters.Add(adapter);
            return Task.FromResult<IMultiMemoryParticipantAdapter>(adapter);
        });
        var previous = MultiMemoryTransactionCoordinator.FailureInjector.Value;
        MultiMemoryTransactionCoordinator.FailureInjector.Value = (point, _) =>
            point == MultiMemoryTransactionTransition.RecordDeleted ? new IOException("hold full proof") : null;
        try
        {
            var pending = await coordinator.RecoverAsync(scope);
            Assert.Equal(MultiMemoryOutcome.CommittedCleanupPending, pending.Outcome);
            Assert.Equal(rejected ? ["rejected-plugin"] : Array.Empty<string>(), pending.NonAdmittedParticipants.Select(p => p.ParticipantIdentity));
            Assert.All(pending.Participants, p => Assert.True(p.Committed));
            Assert.Equal(["a", "b"], adapters.Select(a => a.Subject));
            Assert.All(adapters, a => Assert.Equal(1, a.Verifications));
            var full = MultiMemoryTransactionRecordCodec.Read(dir, scope);
            Assert.True(MultiMemoryTransactionRecordCodec.HasCompleteProof(full));
            var maintenance = new TransactionMaintenanceAdapter();
            var projection = maintenance.Project(full, scope);
            Assert.Equal(!rejected, projection.IsTerminalAndVerified);
            Assert.Equal(!rejected, maintenance.EvaluateCleanup(projection, new HashSet<string>()).Eligible);
            Assert.Equal(record.RejectedTransactionalParticipants?.Select(p => p.ParticipantIdentity),
                full.RejectedTransactionalParticipants?.Select(p => p.ParticipantIdentity));
            Assert.Equal(["a", "b"], full.CompletedParticipants!.Select(p => p.Subject));
        }
        finally { MultiMemoryTransactionCoordinator.FailureInjector.Value = previous; }
        var completed = await coordinator.RecoverAsync(scope);
        Assert.Equal(MultiMemoryOutcome.Committed, completed.Outcome);
        Assert.Equal(rejected ? ["rejected-plugin"] : Array.Empty<string>(), completed.NonAdmittedParticipants.Select(p => p.ParticipantIdentity));
        Assert.All(adapters, a => Assert.Equal(1, a.Verifications));
        Assert.False(File.Exists(journal));
    }

    [Theory]
    [InlineData("unknown operation")]
    [InlineData("unknown subject")]
    [InlineData("wrong kind")]
    [InlineData("unsafe path")]
    [InlineData("duplicate")]
    public void LegacySubsetRejectsUnassociatedTuples(string scenario)
    {
        using var store = CreateStore();
        string dir = store.GetStoreDirForScope("local:notes");
        string path = MultiMemoryTransactionRecordCodec.GetPath(dir);
        string source = Path.Combine(Path.GetDirectoryName(ParticipantJournalFixturePath())!, "transaction-partial-v1.json");
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllBytes(source))!;
        var completions = json["completedParticipants"]!.AsArray();
        var tuple = completions[0]!;
        switch (scenario)
        {
            case "unknown operation": tuple["operationId"] = "other"; break;
            case "unknown subject": tuple["subject"] = "b"; break;
            case "wrong kind": tuple["kind"] = "other"; break;
            case "unsafe path": tuple["evidencePath"] = "../other"; break;
            case "duplicate": completions.Add(tuple.DeepClone()); break;
        }
        Assert.Throws<MultiMemoryTransactionRecordException>(() => MultiMemoryTransactionRecordCodec.ParseVerifiedRecord(
            System.Text.Encoding.UTF8.GetBytes(json.ToJsonString()), "local:notes", path, dir));
    }

    [Fact]
    public void LegacySubsetUpgradeRefusesStaleExpectedRecord()
    {
        using var store = CreateStore();
        const string scope = "local:notes";
        string dir = Directory.CreateDirectory(store.GetStoreDirForScope(scope)).FullName;
        string path = MultiMemoryTransactionRecordCodec.GetPath(dir);
        string fixture = Path.Combine(Path.GetDirectoryName(ParticipantJournalFixturePath())!, "transaction-partial-v1.json");
        File.Copy(fixture, path);
        var expected = MultiMemoryTransactionRecordCodec.Read(dir, scope);
        var full = MultiMemoryTransactionRecordCodec.WithCompletionProof(expected,
            [.. expected.CompletedParticipants!, new("b", "op-b", "memory", "notes/evidence")], expected.UpdatedAt);
        var newer = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllBytes(path))!;
        newer["updatedAt"] = "2026-09-13T00:00:00+00:00";
        File.WriteAllText(path, newer.ToJsonString());
        byte[] retained = File.ReadAllBytes(path);
        var failure = Assert.Throws<MultiMemoryTransactionRecordException>(() =>
            MultiMemoryTransactionRecordCodec.WriteExpected(dir, expected, full));
        Assert.Equal(MultiMemoryFailure.Inconsistent, failure.Failure);
        Assert.Equal(retained, File.ReadAllBytes(path));
    }

    private sealed class ObservingFactory(StoredParticipant plugin) : IMultiMemoryParticipantAdapterFactory
    {
        private readonly TransactionalParticipantAdapterFactory _stock = new([plugin]);
        public Task<IMultiMemoryParticipantAdapter> CreateAsync(MultiMemoryParticipantRequest request, CancellationToken ct) =>
            throw new InvalidOperationException("Recovery must rehydrate");
        public async Task<IMultiMemoryParticipantAdapter> RehydrateAsync(TransactionalParticipantRehydrationRequest request, CancellationToken ct) =>
            new ObservingAdapter(await _stock.RehydrateAsync(request, ct), plugin);
    }

    private sealed class ObservingAdapter(IMultiMemoryParticipantAdapter stock, StoredParticipant plugin) : IMultiMemoryParticipantAdapter
    {
        public string Subject => stock.Subject;
        public string Scope => stock.Scope;
        public string Kind => stock.Kind;
        public string OperationId => stock.OperationId;
        public string EvidencePath => stock.EvidencePath;
        public TransactionalParticipantRecoveryState? RecoveryState => stock.RecoveryState;
        public bool? ObservableStateChanged { get; private set; }
        public async Task RollbackAsync(CancellationToken ct)
        {
            bool before = plugin.RolledBack;
            try { await stock.RollbackAsync(ct); }
            finally { ObservableStateChanged = before != plugin.RolledBack; }
        }
        public Task PrepareAsync(CancellationToken ct) => stock.PrepareAsync(ct);
        public Task CommitAsync(CancellationToken ct) => stock.CommitAsync(ct);
        public Task<MultiMemoryCommitStatus> GetCommitStatusAsync(CancellationToken ct) => stock.GetCommitStatusAsync(ct);
        public Task VerifyCommittedAsync(CancellationToken ct) => stock.VerifyCommittedAsync(ct);
        public Task CleanupAsync(CancellationToken ct) => stock.CleanupAsync(ct);
    }

    private sealed class StoredParticipant : ITransactionalMemoryParticipant
    {
        public string Name => "fixture";
        public string Version => "1";
        public TransactionalParticipantDescriptor Descriptor { get; } = new("prepared-plugin", 1, ["alpha"],
            new Scrinia.Plugin.Abstractions.TransactionalRetryPolicy(), "prepared-key");
        internal bool Committed { get; init; }
        internal bool FailRollback { get; init; }
        internal string? RollbackEvidence { get; init; }
        internal bool RolledBack { get; private set; }
        internal List<string> Addresses { get; } = [];
        public Task<TransactionalParticipantResult> RollbackAsync(TransactionalRollbackContext context, CancellationToken cancellationToken = default)
        {
            Addresses.Add(context.Address.Value);
            if (RollbackEvidence is { } reference)
                return Task.FromResult(new TransactionalParticipantResult(TransactionalParticipantState.Ambiguous,
                    new(Scrinia.Plugin.Abstractions.TransactionalFailureCode.Permanent, "rollback failure", true),
                    new(reference, "journal", "v1")));
            if (FailRollback) throw new IOException("participant rollback failure");
            RolledBack = true;
            return Task.FromResult(new TransactionalParticipantResult(TransactionalParticipantState.RolledBack, null, null));
        }
        public Task<TransactionalCommitStatusResult> GetCommitStatusAsync(TransactionalCommitContext context, CancellationToken cancellationToken = default)
        {
            Addresses.Add(context.Address.Value);
            return Task.FromResult(new TransactionalCommitStatusResult(Committed ? TransactionalCommitStatus.Committed : TransactionalCommitStatus.Prepared, null, null));
        }
        public Task<TransactionalPrepareResult> PrepareAsync(TransactionalPrepareContext context, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Unexpected prepare");
        public Task<TransactionalParticipantResult> CommitAsync(TransactionalCommitContext context, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Unexpected commit");
    }

    [Fact]
    public async Task RecoverAsync_MalformedRecordIsRetainedAndTyped()
    {
        using var store = CreateStore();
        string directory = store.GetStoreDirForScope("local:notes");
        Directory.CreateDirectory(directory);
        string path = MultiMemoryTransactionRecordCodec.GetPath(directory);
        File.WriteAllText(path, "{\"format\":\"scrinia.multi-memory-transaction\"");

        MultiMemoryAggregateResult result = await new MultiMemoryTransactionCoordinator(store)
            .RecoverAsync("local:notes");

        result.Outcome.Should().Be(MultiMemoryOutcome.RecoveryRequired);
        result.Failure.Should().Be(MultiMemoryFailure.Malformed);
        result.Warning.Should().NotContain("format");
        File.ReadAllText(path).Should().StartWith("{\"format\"");
    }

    [Fact]
    public async Task RecoverAsync_MismatchedAdapterIsAmbiguousAndRetainsEvidence()
    {
        using var store = CreateStore();
        string directory = store.GetStoreDirForScope("local:notes");
        Directory.CreateDirectory(directory);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        MultiMemoryTransactionRecordCodec.Write(directory, new MultiMemoryTransactionRecord(
            MultiMemoryTransactionRecordCodec.FormatName, 1, "tx-4", "local:notes",
            MultiMemoryTransactionState.Committed,
            [new MultiMemoryParticipantManifest("a", "op-a", "memory")], now, now));
        var adapter = new RecoveryTestAdapter("wrong", "op-a");

        MultiMemoryAggregateResult result = await new MultiMemoryTransactionCoordinator(store,
            (_, _) => Task.FromResult<IMultiMemoryParticipantAdapter>(adapter)).RecoverAsync("local:notes");

        result.Outcome.Should().Be(MultiMemoryOutcome.RecoveryRequired);
        result.Failure.Should().Be(MultiMemoryFailure.Ambiguous);
        adapter.CommitCalls.Should().Be(0);
        File.Exists(MultiMemoryTransactionRecordCodec.GetPath(directory)).Should().BeTrue();
    }

    [Fact]
    public void FileMemoryStoreRecovery_IsolatedToTheSelectedScope()
    {
        using var store = CreateStore();
        string blockedDirectory = store.GetStoreDirForScope("local:notes");
        Directory.CreateDirectory(blockedDirectory);
        File.WriteAllText(MultiMemoryTransactionRecordCodec.GetPath(blockedDirectory), "not-json");

        FluentActions.Invoking(() => store.LoadIndex("local:notes"))
            .Should().Throw<RestoreRecoveryException>();
        store.LoadIndex("local:other").Should().BeEmpty();
    }

    [Theory]
    [InlineData("versions/.append-journal.json")]
    [InlineData(".restore-journal.json")]
    public void FreshFileMemoryStore_UsesPersistedCompletionProofForCleanupOnlyRecovery(string evidencePath)
    {
        string root = Path.Combine(Path.GetTempPath(), "scrinia-b3-proof-" + Guid.NewGuid().ToString("N"));
        try
        {
            string recordPath;
            using (var initial = CreateStore(root))
            {
                string directory = initial.GetStoreDirForScope("local:notes");
                Directory.CreateDirectory(directory);
                DateTimeOffset now = DateTimeOffset.UtcNow;
                var record = new MultiMemoryTransactionRecord(MultiMemoryTransactionRecordCodec.FormatName, 1,
                    "tx-proof", "local:notes", MultiMemoryTransactionState.Committed,
                    [new MultiMemoryParticipantManifest("a", "op-a", "memory")], now, now);
                record = MultiMemoryTransactionRecordCodec.WithCompletionProof(record,
                    [new MultiMemoryParticipantCompletion("a", "op-a", "memory", evidencePath)], now);
                MultiMemoryTransactionRecordCodec.Write(directory, record);
                recordPath = MultiMemoryTransactionRecordCodec.GetPath(directory);
            }

            using var restarted = CreateStore(root);
            restarted.LoadIndex("local:notes").Should().BeEmpty();
            File.Exists(recordPath).Should().BeFalse();
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public async Task FreshFileMemoryStore_RecoversAfterCommittedAppendEvidenceWasCleanedUp()
    {
        string root = Path.Combine(Path.GetTempPath(), "scrinia-b3-real-append-" + Guid.NewGuid().ToString("N"));
        try
        {
            string recordPath;
            byte[] liveArtifact;
            byte[] liveSidecar;
            using (var initial = CreateStore(root))
            {
                await initial.StoreAsync(MemoryWrite.Create(MemoryAddress.Parse("/target"), "local:notes", ["live"]));
                liveArtifact = await File.ReadAllBytesAsync(initial.ArtifactPath("target", "local:notes"));
                liveSidecar = await File.ReadAllBytesAsync(initial.MetaPath("target", "local:notes"));
                string directory = initial.GetStoreDirForScope("local:notes");
                string artifactPath = Path.GetFileName(initial.ArtifactPath("target", "local:notes"));
                string sidecarPath = Path.GetFileName(initial.MetaPath("target", "local:notes"));
                var transaction = new AppendTransaction(
                    "append-real-proof", MemoryAddress.Parse("/target"), "local:notes", false,
                    RawMemberSnapshot.Capture(artifactPath, true, liveArtifact),
                    RawMemberSnapshot.Capture(sidecarPath, true, liveSidecar),
                    RawMemberSnapshot.Capture(artifactPath, true, liveArtifact),
                    RawMemberSnapshot.Capture(sidecarPath, true, liveSidecar),
                    new ArchivePlan(false, null, null, ArchiveMemberStatus.NotRequired,
                        ArchiveMemberStatus.NotRequired, []), DateTimeOffset.UtcNow);
                AppendJournal journal = AppendJournalCodec.WithState(
                    AppendJournalCodec.CreatePrepared(transaction), AppendJournalState.NewPairInProgress);
                journal = AppendJournalCodec.WithState(journal, AppendJournalState.Committed,
                    Convert.ToHexStringLower(SHA256.HashData(liveArtifact.Concat(liveSidecar).ToArray())));
                string evidencePath = Path.Combine(directory, "versions", AppendJournal.FileName);
                Directory.CreateDirectory(Path.GetDirectoryName(evidencePath)!);
                byte[] evidence = AppendJournalCodec.Serialize(journal);
                AppendJournalCodec.ParseLegacyJournal(evidence, "local:notes", evidencePath, directory);
                await File.WriteAllBytesAsync(evidencePath, evidence);

                recordPath = WriteCompletionProof(initial, "append-real-proof", "target",
                    "append-real-proof", "memory", "versions/" + AppendJournal.FileName);
                File.Delete(evidencePath);
            }

            using var restarted = CreateStore(root);
            restarted.LoadIndex("local:notes").Should().ContainSingle(entry => entry.Name == "target");
            (await File.ReadAllBytesAsync(restarted.ArtifactPath("target", "local:notes"))).Should().Equal(liveArtifact);
            (await File.ReadAllBytesAsync(restarted.MetaPath("target", "local:notes"))).Should().Equal(liveSidecar);
            File.Exists(recordPath).Should().BeFalse();
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public async Task FreshFileMemoryStore_RecoversAfterCompletedRestoreEvidenceWasCleanedUp()
    {
        string root = Path.Combine(Path.GetTempPath(), "scrinia-b3-real-restore-" + Guid.NewGuid().ToString("N"));
        try
        {
            string recordPath;
            byte[] liveArtifact;
            byte[] liveSidecar;
            using (var initial = CreateStore(root))
            {
                await initial.StoreAsync(MemoryWrite.Create(MemoryAddress.Parse("/target"), "local:notes", ["live"]));
                ArtifactEntry entry = initial.LoadIndex("local:notes").Should().ContainSingle().Subject;
                liveArtifact = await File.ReadAllBytesAsync(initial.ArtifactPath("target", "local:notes"));
                liveSidecar = await File.ReadAllBytesAsync(initial.MetaPath("target", "local:notes"));
                string directory = initial.GetStoreDirForScope("local:notes");
                RestoreJournal journal = RestoreJournalCodec.WithCompleted(
                    RestoreJournalCodec.CreatePrepared("local:notes",
                        [new RestoreJournalPayload(entry, liveArtifact, liveSidecar)]));
                const string restoreJournalFileName = ".restore-journal.json";
                string evidencePath = Path.Combine(directory, restoreJournalFileName);
                byte[] evidence = RestoreJournalCodec.Serialize(journal);
                RestoreJournalCodec.ParseLegacyJournal(evidence, "local:notes", evidencePath);
                await File.WriteAllBytesAsync(evidencePath, evidence);

                recordPath = WriteCompletionProof(initial, "restore-real-proof", "target",
                    "restore-real-proof", "memory", restoreJournalFileName);
                File.Delete(evidencePath);
            }

            using var restarted = CreateStore(root);
            restarted.LoadIndex("local:notes").Should().ContainSingle(entry => entry.Name == "target");
            (await File.ReadAllBytesAsync(restarted.ArtifactPath("target", "local:notes"))).Should().Equal(liveArtifact);
            (await File.ReadAllBytesAsync(restarted.MetaPath("target", "local:notes"))).Should().Equal(liveSidecar);
            File.Exists(recordPath).Should().BeFalse();
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    private static string WriteCompletionProof(FileMemoryStore store, string transactionId,
        string subject, string operationId, string kind, string evidencePath)
    {
        string directory = store.GetStoreDirForScope("local:notes");
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var record = new MultiMemoryTransactionRecord(MultiMemoryTransactionRecordCodec.FormatName, 1,
            transactionId, "local:notes", MultiMemoryTransactionState.Committed,
            [new MultiMemoryParticipantManifest(subject, operationId, kind)], now, now);
        record = MultiMemoryTransactionRecordCodec.WithCompletionProof(record,
            [new MultiMemoryParticipantCompletion(subject, operationId, kind, evidencePath)], now);
        MultiMemoryTransactionRecordCodec.Write(directory, record);
        return MultiMemoryTransactionRecordCodec.GetPath(directory);
    }

    private static FileMemoryStore CreateStore() =>
        new(Path.Combine(Path.GetTempPath(), "scrinia-b3-recovery-" + Guid.NewGuid().ToString("N")));

    private static FileMemoryStore CreateStore(string root) => new(root);

    private static string ParticipantJournalFixturePath([CallerFilePath] string sourcePath = "") =>
        Path.Combine(Path.GetDirectoryName(sourcePath)!, "Fixtures", "persistence", "transaction-participants-v1.json");

    private sealed class RecoveryTestAdapter : IMultiMemoryParticipantAdapter
    {
        internal RecoveryTestAdapter(string subject, string operationId) =>
            (Subject, OperationId) = (subject, operationId);

        public string Kind => "memory";
        public string Scope => "local:notes";
        public string Subject { get; }
        public string OperationId { get; }
        public string EvidencePath => "notes/evidence";
        internal int CommitCalls { get; private set; }
        internal int Verifications { get; private set; }
        public Task PrepareAsync(CancellationToken _) => Task.CompletedTask;
        public Task<MultiMemoryCommitStatus> GetCommitStatusAsync(CancellationToken _) =>
            Task.FromResult(MultiMemoryCommitStatus.Unknown);
        public Task CommitAsync(CancellationToken _) { CommitCalls++; return Task.CompletedTask; }
        public Task VerifyCommittedAsync(CancellationToken _) { Verifications++; return Task.CompletedTask; }
        public Task RollbackAsync(CancellationToken _) => Task.CompletedTask;
        public Task CleanupAsync(CancellationToken _) => Task.CompletedTask;
    }
}
