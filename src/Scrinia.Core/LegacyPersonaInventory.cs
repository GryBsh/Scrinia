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
        if (!member.IsHistorical || !PathContainment.IsWithin(store.WorkspaceRoot, directory) ||
            !PathContainment.IsWithin(directory, member.BodyPath))
            throw new ScopeContainmentException("local:agent");
        using var barrier = HoldNmpRecoveryBarrier(store, lease, includeCurrent: true, ct, requiredDirectory: directory);
        RecoveryFileType.RequireRegularFile(member.BodyPath);
        return await File.ReadAllTextAsync(member.BodyPath, ct);
    }

    // Historical carriers have no admitted replay path. Prove their physical scopes even
    // when a journal is the only file. The current NMP transaction owns its own scope.
    internal static IDisposable HoldNmpRecoveryBarrier(IMemoryStore store, WorkspaceLease lease, bool includeCurrent,
        CancellationToken ct, string? requiredDirectory = null)
    {
        lease.AssertValid(store.WorkspaceRoot);
        var held = new NmpScopeLocks();
        try
        {
            InspectNmpScopes(store, includeCurrent, held, requiredDirectory, ct);
            return held;
        }
        catch { held.Dispose(); throw; }
    }

    internal static void VerifyNmpRecoveryBeforeDeletion(IMemoryStore store, WorkspaceLease lease,
        bool includeCurrent, CancellationToken ct)
    {
        // Exclusive admission prevents competing writes. Creating a historical scope lock
        // here would change the shared base fingerprint between its two freshness checks.
        lease.AssertValid(store.WorkspaceRoot, requireExclusive: true);
        InspectNmpScopes(store, includeCurrent, readLocks: null, requiredDirectory: null, ct);
    }

    private static void InspectNmpScopes(IMemoryStore store, bool includeCurrent, NmpScopeLocks? readLocks,
        string? requiredDirectory, CancellationToken ct)
    {
        // Shared-admission readers lock historical scopes in order, ahead of the current
        // scope (which the ordinary current-layout reader can acquire itself).
        bool verifiedRequiredDirectory = requiredDirectory is null;
        foreach (var (directory, _) in NmpDirectories(store.WorkspaceRoot)
            .Where(item => includeCurrent || item.Historical)
            .OrderByDescending(item => item.Historical).ThenBy(item => item.Directory, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            string lockPath = Path.Combine(directory, ".lock");
            if (!PathContainment.IsWithin(directory, lockPath)) throw new ScopeContainmentException("local:agent");
            if (readLocks is not null) readLocks.Add(FileLock.AcquireShared(lockPath, TimeSpan.FromSeconds(5), ct));
            VerifyRecovery(store, directory, ct);
            if (directory == requiredDirectory) verifiedRequiredDirectory = true;
        }
        if (!verifiedRequiredDirectory) throw new ScopeContainmentException("local:agent");
    }

    private sealed class NmpScopeLocks : IDisposable
    {
        private readonly Stack<FileLock> _held = new();
        internal void Add(FileLock scopeLock) => _held.Push(scopeLock);
        public void Dispose()
        {
            while (_held.TryPop(out var scopeLock)) scopeLock.Dispose();
        }
    }

    private static void VerifyRecovery(IMemoryStore store, string directory, CancellationToken ct)
    {
        const string scope = "local:agent";
        var evidence = store is FileMemoryStore files
            ? files.DiscoverRecoveryForScope(scope, directory, ct)
            : new RecoveryDiscoveryCoordinator().Discover(scope, directory, cancellationToken: ct);
        if (evidence.BlockingEvidence is { } block) throw FileMemoryStore.CreateDiscoveryRecoveryException(block);
        if (evidence.CoordinatorRecord is { } coordinator)
            throw FileMemoryStore.CreateDiscoveryRecoveryException(new RecoveryBlock(scope,
                MultiMemoryTransactionRecordCodec.GetPath(directory), null, coordinator.TransactionId,
                RecoveryBlockReason.Inconsistent, "The persona scope has pending coordinator evidence."));
        if (evidence.Candidates.Count > 0)
        {
            var candidate = evidence.Candidates[0];
            throw FileMemoryStore.CreateDiscoveryRecoveryException(new RecoveryBlock(scope, candidate.EvidencePath,
                candidate.Operation, candidate.OperationId, RecoveryBlockReason.Inconsistent,
                "The persona scope has pending recovery evidence."));
        }
    }

    private static IEnumerable<(string Directory, bool Historical)> NmpDirectories(string root)
    {
        string scrinia = Path.Combine(root, ".scrinia");
        string topics = Path.Combine(scrinia, "topics");
        var directories = new List<(string Directory, bool Historical)>
        {
            (PathRouter.ToStoreDir("local:agent", root), false),
            (Path.Combine(scrinia, "store", "agent"), true),
            (Path.Combine(topics, "agent"), true)
        };
        if (Exists(topics))
        {
            // The existing layout mapper strips these prefixes case-insensitively.
            foreach (string directory in Directory.EnumerateDirectories(topics))
            {
                string prefix = Path.GetFileName(directory);
                if (prefix.Equals("entity", StringComparison.OrdinalIgnoreCase) ||
                    prefix.Equals("memory", StringComparison.OrdinalIgnoreCase))
                    directories.Add((Path.Combine(directory, "agent"), true));
            }
        }
        return directories.Where(item => Exists(item.Directory));

        bool Exists(string directory)
        {
            if (!PathContainment.IsWithin(root, directory)) throw new ScopeContainmentException("local:agent");
            try
            {
                if ((File.GetAttributes(directory) & FileAttributes.Directory) == 0)
                    throw new ScopeContainmentException("local:agent");
                return true;
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }
    }

    internal static IReadOnlyList<LegacyPersonaMember> Enumerate(IMemoryStore store, WorkspaceLease lease, CancellationToken ct)
    {
        lease.AssertValid(store.WorkspaceRoot);
        if (lease.CapturedAbsentWorkspace) return [];
        var members = new List<LegacyPersonaMember>();
        Collect(PathRouter.ToFileEntityDir("agent", store.WorkspaceRoot), ".md", true);
        foreach (var (directory, historical) in NmpDirectories(store.WorkspaceRoot))
            Collect(directory, ".nmp2", false, historical);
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
