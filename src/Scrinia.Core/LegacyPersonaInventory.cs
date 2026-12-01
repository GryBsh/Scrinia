using Scrinia.Core.Bundles;
using Scrinia.Core.Models;

namespace Scrinia.Core;

internal sealed record LegacyPersonaMember(MemoryAddress Address, string BodyPath, string? MetaPath, bool IsMarkdown);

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

    internal static IReadOnlyList<LegacyPersonaMember> Enumerate(IMemoryStore store, WorkspaceLease lease, CancellationToken ct)
    {
        lease.AssertValid(store.WorkspaceRoot);
        if (lease.CapturedAbsentWorkspace) return [];
        var members = new List<LegacyPersonaMember>();
        Collect(PathRouter.ToFileEntityDir("agent", store.WorkspaceRoot), ".md", true);
        Collect(PathRouter.ToStoreDir("local:agent", store.WorkspaceRoot), ".nmp2", false);
        return members.OrderBy(member => member.Address.Value, StringComparer.Ordinal)
            .ThenByDescending(member => member.IsMarkdown).ToArray();

        void Collect(string directory, string extension, bool markdown)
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
                    members.Add(new(address, body, File.Exists(meta) ? meta : null, markdown));
                }
            }
            catch (DirectoryNotFoundException) { /* This representation has never been created. */ }
        }
    }
}
