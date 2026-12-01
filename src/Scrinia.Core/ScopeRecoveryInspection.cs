namespace Scrinia.Core;

internal static class ScopeRecoveryInspection
{
    internal static void VerifyExistingScope(IMemoryStore store, WorkspaceLease lease, string scope, CancellationToken ct)
    {
        lease.AssertValid(store.WorkspaceRoot);
        string directory = PathRouter.ToStoreDir(scope, store.WorkspaceRoot);
        if (!PathContainment.IsWithin(store.WorkspaceRoot, directory)) throw new ScopeContainmentException(scope);
        try
        {
            if ((File.GetAttributes(directory) & FileAttributes.Directory) == 0)
                throw new ScopeContainmentException(scope);
        }
        catch (DirectoryNotFoundException) { return; }
        catch (FileNotFoundException) { return; }
        string lockPath = Path.Combine(directory, ".lock");
        if (!PathContainment.IsWithin(directory, lockPath)) throw new ScopeContainmentException(scope);
        using var scopeLock = lease.IsExclusive ? null : FileLock.AcquireShared(lockPath, TimeSpan.FromSeconds(5), ct);
        VerifyNoPendingEvidence(store, scope, directory, ct);
    }

    internal static void VerifyNoPendingEvidence(IMemoryStore store, string scope, string directory, CancellationToken ct)
    {
        var evidence = store is FileMemoryStore files
            ? files.DiscoverRecoveryForScope(scope, directory, ct)
            : new RecoveryDiscoveryCoordinator().Discover(scope, directory, cancellationToken: ct);
        if (evidence.BlockingEvidence is { } block) throw FileMemoryStore.CreateDiscoveryRecoveryException(block);
        if (evidence.CoordinatorRecord is { } coordinator)
            throw FileMemoryStore.CreateDiscoveryRecoveryException(new RecoveryBlock(scope,
                MultiMemoryTransactionRecordCodec.GetPath(directory), null, coordinator.TransactionId,
                RecoveryBlockReason.Inconsistent, "The scope has pending coordinator evidence."));
        if (evidence.Candidates.Count > 0)
        {
            var candidate = evidence.Candidates[0];
            throw FileMemoryStore.CreateDiscoveryRecoveryException(new RecoveryBlock(scope, candidate.EvidencePath,
                candidate.Operation, candidate.OperationId, RecoveryBlockReason.Inconsistent,
                "The scope has pending recovery evidence."));
        }
    }
}
