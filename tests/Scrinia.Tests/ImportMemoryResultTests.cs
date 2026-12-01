using Scrinia.Core;
using Scrinia.Core.Models;
using Xunit;

namespace Scrinia.Tests;

/// <summary>
/// Verifies that the per-memory import result (<see cref="ImportMemoryResult"/>) carries the outcome
/// of the journaled write and the scoped restore-journal transaction ID.
/// </summary>
public class ImportTopicEntriesResultTests
{
    [Fact]
    public void ImportMemoryResult_UsesWholeMemoryOutcomeAndCarriesRecovery()
    {
        var recovery = new RecoveryInfo("/scope/.restore-journal.json", "recoveryRequired",
            "resolve retained restore journal", "completed-journal cleanup deferred");
        ImportMemoryResult import = new(
            WholeMemoryOutcome.Replaced,
            new ArtifactEntry(MemoryAddress.Parse("/api/flow"), "artifacts/api/flow.nmp2", 1, 12, DateTimeOffset.UtcNow),
            "47bf1102-0000-0000-0000-000000000000",
            "Import committed; completed-journal cleanup deferred.",
            recovery);

        Assert.Equal(WholeMemoryOutcome.Replaced, import.Outcome);
        Assert.Equal("47bf1102-0000-0000-0000-000000000000", import.OperationId);
        Assert.Same(recovery, import.Recovery);
    }

    [Fact]
    public void ImportTopicEntries_ReturnsCreatedForNewMemory()
    {
        using var scope = new TestHelpers.StoreScope();
        var result = ImportFixture.ImportOneTopic(scope, "fresh.nmp2");
        Assert.Equal(WholeMemoryOutcome.Created, result.Outcome);
        // The operation id is the scoped RestoreJournal.TransactionId — a canonical N-format GUID.
        Assert.False(string.IsNullOrEmpty(result.OperationId));
        Assert.True(Guid.TryParseExact(result.OperationId, "N", out _));
    }

    [Fact]
    public void ImportTopicEntries_ReturnsReplacedForExistingMemory()
    {
        using var scope = new TestHelpers.StoreScope();
        ImportFixture.Prepopulate(scope, "existing.nmp2");
        var result = ImportFixture.ImportOneTopic(scope, "existing.nmp2");
        Assert.Equal(WholeMemoryOutcome.Replaced, result.Outcome);
    }
}
