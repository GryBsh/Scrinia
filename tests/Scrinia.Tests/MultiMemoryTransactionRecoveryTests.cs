using FluentAssertions;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Scrinia.Core;
using Scrinia.Core.Models;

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
        public Task PrepareAsync(CancellationToken _) => Task.CompletedTask;
        public Task<MultiMemoryCommitStatus> GetCommitStatusAsync(CancellationToken _) =>
            Task.FromResult(MultiMemoryCommitStatus.Unknown);
        public Task CommitAsync(CancellationToken _) { CommitCalls++; return Task.CompletedTask; }
        public Task VerifyCommittedAsync(CancellationToken _) => Task.CompletedTask;
        public Task RollbackAsync(CancellationToken _) => Task.CompletedTask;
        public Task CleanupAsync(CancellationToken _) => Task.CompletedTask;
    }
}
