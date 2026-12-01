using Scrinia.Core.Bundles;
using Scrinia.Core.Models;

namespace Scrinia.Core;

internal sealed record LegacyPersonaMember(MemoryAddress Address, string BodyPath, string? MetaPath, bool IsMarkdown)
{
    internal bool IsHistorical { get; init; }
}

internal static class LegacyPersonaInventory
{
    internal const string Conflict = "LEGACY_PERSONA_CONFLICT";
    internal const string Resolution = "Back up both representations and resolve the conflict manually.";
    internal const string Retired = "Stored personas are retired data.";
    internal const string Overlap = "An additional legacy representation exists at this address.";

    internal static bool IsPersona(string path) => path.StartsWith("/agent/", StringComparison.OrdinalIgnoreCase);

    // The representations are owned by separate transaction locks. Hold exclusive workspace
    // admission across selection and deletion so another writer cannot add the other one.
    internal static WorkspaceLease EnterDeletion(IMemoryStore store, CancellationToken ct)
    {
        var admission = new WorkspaceAdmission(store.WorkspaceRoot, null);
        WorkspaceLease lease = admission.EnterRestore(TimeSpan.FromMinutes(5), ct);
        try
        {
            try { BundleRestoreCoordinator.RecoverUnderLease(lease, BundleReadLimits.Default, ct); }
            finally { if (store is FileMemoryStore files) files.InvalidateCaches(); }
            return lease;
        }
        catch { lease.Dispose(); throw; }
    }

    // Historical directories cannot be replayed through a current-layout store. Inspect the
    // actual scope under its lock, leaving any retained evidence and its resolution in place.
    internal static async Task<string> ReadHistoricalArtifactAsync(FileMemoryStore store, WorkspaceLease lease,
        LegacyPersonaMember member, CancellationToken ct)
    {
        lease.AssertValid(store.WorkspaceRoot);
        string directory = Path.GetDirectoryName(member.BodyPath)!;
        string lockPath = Path.Combine(directory, ".lock");
        if (!member.IsHistorical || !PathContainment.IsWithin(store.WorkspaceRoot, directory) ||
            !PathContainment.IsWithin(directory, lockPath) || !PathContainment.IsWithin(directory, member.BodyPath))
            throw new ScopeContainmentException("local:agent");
        using var scopeLock = FileLock.AcquireShared(lockPath, TimeSpan.FromSeconds(5), ct);
        const string scope = "local:agent";
        var evidence = store.DiscoverRecoveryForScope(scope, directory, ct);
        if (evidence.BlockingEvidence is { } block) throw FileMemoryStore.CreateDiscoveryRecoveryException(block);
        if (evidence.CoordinatorRecord is { } coordinator)
            throw FileMemoryStore.CreateDiscoveryRecoveryException(new RecoveryBlock(scope,
                MultiMemoryTransactionRecordCodec.GetPath(directory), null, coordinator.TransactionId,
                RecoveryBlockReason.Inconsistent, "The historical persona scope has pending coordinator evidence."));
        if (evidence.Candidates.Count > 0)
        {
            var candidate = evidence.Candidates[0];
            throw FileMemoryStore.CreateDiscoveryRecoveryException(new RecoveryBlock(scope, candidate.EvidencePath,
                candidate.Operation, candidate.OperationId, RecoveryBlockReason.Inconsistent,
                "The historical persona scope has pending recovery evidence."));
        }
        RecoveryFileType.RequireRegularFile(member.BodyPath);
        return await File.ReadAllTextAsync(member.BodyPath, ct);
    }

    internal static IReadOnlyList<LegacyPersonaMember> Enumerate(IMemoryStore store, WorkspaceLease lease, CancellationToken ct)
    {
        lease.AssertValid(store.WorkspaceRoot);
        if (lease.CapturedAbsentWorkspace) return [];
        var members = new List<LegacyPersonaMember>();
        Collect(PathRouter.ToFileEntityDir("agent", store.WorkspaceRoot), ".md", true);
        Collect(PathRouter.ToStoreDir("local:agent", store.WorkspaceRoot), ".nmp2", false);
        string root = Path.Combine(store.WorkspaceRoot, ".scrinia");
        Collect(Path.Combine(root, "store", "agent"), ".nmp2", false, historical: true);
        string topics = Path.Combine(root, "topics");
        Collect(Path.Combine(topics, "agent"), ".nmp2", false, historical: true);
        if (Directory.Exists(topics))
        {
            // StoreLayoutMigration strips the first entity/ or memory/ component case-insensitively.
            foreach (string directory in Directory.EnumerateDirectories(topics))
            {
                string prefix = Path.GetFileName(directory);
                if (prefix.Equals("entity", StringComparison.OrdinalIgnoreCase) ||
                    prefix.Equals("memory", StringComparison.OrdinalIgnoreCase))
                    Collect(Path.Combine(directory, "agent"), ".nmp2", false, historical: true);
            }
        }
        return members.OrderBy(member => member.Address.Value, StringComparer.Ordinal)
            .ThenByDescending(member => member.IsMarkdown).ToArray();

        void Collect(string directory, string extension, bool markdown, bool historical = false)
        {
            if (!PathContainment.IsWithin(store.WorkspaceRoot, directory))
                throw new ScopeContainmentException("local:agent");
            try
            {
                // Native wildcard matching preserves the filesystem's existing extension lookup rules.
                IEnumerable<string> bodies = Directory.EnumerateFiles(directory, "*" + extension);
                if (markdown)
                {
                    var orphans = Directory.EnumerateFiles(directory, "*.meta.json")
                        .Select(meta => meta[..^".meta.json".Length] + extension)
                        .Where(body => !File.Exists(body));
                    bodies = bodies.Concat(orphans);
                }
                foreach (string body in bodies)
                {
                    ct.ThrowIfCancellationRequested();
                    string name = Path.GetFileNameWithoutExtension(body);
                    if (!FileEntityName.IsValid(name) || !MemoryAddress.TryParse("/agent/" + name, out var address, out _))
                        continue;
                    string meta = Path.Combine(directory, name + ".meta.json");
                    if (!PathContainment.IsWithin(directory, body) || !PathContainment.IsWithin(directory, meta))
                        throw new ScopeContainmentException("local:agent");
                    members.Add(new(address, body, File.Exists(meta) ? meta : null, markdown) { IsHistorical = historical });
                }
            }
            catch (DirectoryNotFoundException) { /* This representation has never been created. */ }
        }
    }
}
