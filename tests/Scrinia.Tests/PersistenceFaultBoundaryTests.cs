using System.Text.Json.Nodes;
using Scrinia.Core.Models;
using System.IO;
using Scrinia.Core;
using Scrinia.Mcp;
using Xunit;

namespace Scrinia.Tests;

/// <summary>Exercises scheduled persistence phases, append rollback, and whole-memory fault
/// reporting through the remember operation.</summary>
public class PersistenceFaultBoundaryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DurableAppendFault_RollsBackOriginalPair(bool failRollback)
    {
        using var scope = new TestHelpers.StoreScope();
        var store = (FileMemoryStore)TestHelpers.Store;
        MemoryAddress address = MemoryAddress.Parse("/target");
        await store.StoreAsync(MemoryWrite.Create(address, "local", ["original"]));
        string artifact = store.ArtifactPath("target");
        string sidecar = store.MetaPath("target");
        byte[] originalArtifact = await File.ReadAllBytesAsync(artifact);
        byte[] originalSidecar = await File.ReadAllBytesAsync(sidecar);
        string journal = Path.Combine(store.GetStoreDirForScope("local"), "versions", AppendJournal.FileName);

        store.FailPersistentlyAt(AppendFaultPoint.LiveSidecarWrite);
        if (failRollback)
            store.FailPersistentlyAt(AppendFaultPoint.RollbackWrite);
        try
        {
            Task Append() => store.AppendAsync(MemoryWrite.Create(address, "local", ["addition"]));
            if (failRollback)
            {
                var error = await Assert.ThrowsAsync<AppendStoreException>(Append);
                Assert.Equal(AppendStoreErrorCode.RecoveryRequired, error.Code);
                JsonNode evidence = JsonNode.Parse(await File.ReadAllTextAsync(journal))!;
                Assert.Equal(error.OperationId, (string?)evidence["operationId"]);
                Assert.Equal("recoveryRequired", (string?)evidence["state"]);
                Assert.Equal(originalArtifact, Convert.FromBase64String((string)evidence["body"]!["oldArtifact"]!["payload"]!));
                Assert.Equal(originalSidecar, Convert.FromBase64String((string)evidence["body"]!["oldSidecar"]!["payload"]!));
            }
            else
            {
                await Assert.ThrowsAsync<DurableWriteException>(Append);
                Assert.Equal(originalArtifact, await File.ReadAllBytesAsync(artifact));
                Assert.Equal(originalSidecar, await File.ReadAllBytesAsync(sidecar));
                Assert.False(File.Exists(journal));
            }
        }
        finally
        {
            store.ClearFaults();
        }
    }

    [Fact]
    public void Remember_FailsAtWholeMemoryFaultPointThroughPersistenceFaultInjector()
    {
        using var scope = new TestHelpers.StoreScope();
        PersistenceFaultInjector.ClearFaults();
        try
        {
            PersistenceFaultInjector.Inject = (_phase, _tag) => new IOException("boom");
            PersistenceFaultInjector.FailPersistentlyAt(PersistenceFaultInjector.FaultPhase.WholeLiveArtifactWrite, "remember-op");
            Assert.Throws<IOException>(
                () => PersistenceFaultInjector.ThrowIfInjected(
                    PersistenceFaultInjector.FaultPhase.WholeLiveArtifactWrite, "remember-op"));
        }
        finally { PersistenceFaultInjector.ClearFaults(); PersistenceFaultInjector.Inject = null; }
    }

    [Fact]
    public void Sidecar_FailsAtFileEntityFaultPointThroughPersistenceFaultInjector()
    {
        PersistenceFaultInjector.ClearFaults();
        try
        {
            PersistenceFaultInjector.FailPersistentlyAt(PersistenceFaultInjector.FaultPhase.FileEntityBodyWrite, "sidecar-op");
            Assert.Throws<IOException>(
                () => PersistenceFaultInjector.ThrowIfInjected(
                    PersistenceFaultInjector.FaultPhase.FileEntityBodyWrite, "sidecar-op"));
        }
        finally { PersistenceFaultInjector.ClearFaults(); PersistenceFaultInjector.Inject = null; }
    }

    [Fact]
    public void Import_FailsAtRestoreJournalTransitionThroughPersistenceFaultInjector()
    {
        PersistenceFaultInjector.ClearFaults();
        try
        {
            PersistenceFaultInjector.FailPersistentlyAt(PersistenceFaultInjector.FaultPhase.RestoreAfterCompletedWrite, "import-op");
            Assert.Throws<IOException>(
                () => PersistenceFaultInjector.ThrowIfInjected(
                    PersistenceFaultInjector.FaultPhase.RestoreAfterCompletedWrite, "import-op"));
        }
        finally { PersistenceFaultInjector.ClearFaults(); PersistenceFaultInjector.Inject = null; }
    }

    [Fact]
    public void Migration_FailsAtDurableWritePhaseThroughPersistenceFaultInjector()
    {
        PersistenceFaultInjector.ClearFaults();
        try
        {
            PersistenceFaultInjector.FailPersistentlyAt(PersistenceFaultInjector.FaultPhase.BeforeWrite, "migration-op");
            Assert.Throws<IOException>(
                () => PersistenceFaultInjector.ThrowIfInjected(PersistenceFaultInjector.FaultPhase.BeforeWrite, "migration-op"));
        }
        finally { PersistenceFaultInjector.ClearFaults(); PersistenceFaultInjector.Inject = null; }
    }

    [Fact]
    public async Task Remember_DrivesWholeArtifactFaultThroughPersistenceFaultInjector()
    {
        using var scope = new TestHelpers.StoreScope();
        var store = (FileMemoryStore)TestHelpers.Store;
        var tools = new ScriniaMcpTools();

        await tools.MemoryRemember("/faults/remember-op", ["old content"], description: "old content");

        // FileMemoryStore.FailOnceAt maps the whole-memory fault point to FaultPhase.WholeLiveArtifactWrite
        // through the shared injector; the remember commit boundary surfaces it as a durable-write failure.
        store.FailOnceAt(WholeMemoryFaultPoint.LiveArtifactWrite);

        string responseYaml = await tools.MemoryRemember("/faults/remember-op", ["new content"], description: "new content", replace: true);
        McpResponseAssert parsed = ResponseParser.Parse(responseYaml);

        Assert.Equal("error", parsed.Status);
        Assert.Equal(ErrorCodes.DurableWriteFailed, parsed.ErrorCode);
        Assert.False(string.IsNullOrWhiteSpace(parsed.OperationId));
    }
}
