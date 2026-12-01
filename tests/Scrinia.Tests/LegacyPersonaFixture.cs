using Scrinia.Core;
using Scrinia.Core.Encoding;

namespace Scrinia.Tests;

internal static class LegacyPersonaFixture
{
    internal static void SeedMarkdown(string workspaceRoot, string name, string body, string metadataJson = "{}")
    {
        string directory = PathRouter.ToFileEntityDir("agent", workspaceRoot);
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, name + ".md");
        File.WriteAllText(path, body);
        File.WriteAllText(Path.ChangeExtension(path, ".meta.json"), metadataJson);
    }

    internal static string SeedMarkdownRecovery(string root, string subject)
    {
        string directory = Directory.CreateDirectory(PathRouter.ToFileEntityDir("agent", root)).FullName;
        string id = Guid.NewGuid().ToString("N");
        string evidence = Path.Combine(directory, $".file-entity-{id}.recovery");
        if (subject == "corrupt") File.WriteAllText(evidence, "{");
        else
        {
            string body = Path.Combine(directory, subject + ".md");
            string meta = Path.ChangeExtension(body, ".meta.json");
            var mutation = new FileEntityMutation("agent", subject, body, meta,
                Path.Combine(directory, "versions"), [], null, false, false);
            var envelope = new FileEntityTransactionCoordinator(root).CreateEnvelope(mutation,
                RawMemberSnapshot.Capture(body, false, []), RawMemberSnapshot.Capture(meta, false, []),
                id, evidence, null, null);
            File.WriteAllBytes(evidence, RecoveryEnvelopeCodec.Serialize(envelope));
        }
        return evidence;
    }

    internal static Task SeedLegacyAsync(IMemoryStore store, string name, string body) =>
        store.WriteArtifactAsync(name, "local:agent", Nmp2ChunkedEncoder.Encode(body), CancellationToken.None);

    internal static Dictionary<string, byte[]> Snapshot(string workspaceRoot)
    {
        string directory = Path.Combine(workspaceRoot, ".scrinia");
        return Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Where(path => !path.EndsWith(".lock", StringComparison.Ordinal))
            .ToDictionary(path => Path.GetRelativePath(directory, path).Replace('\\', '/'), File.ReadAllBytes,
                StringComparer.Ordinal);
    }
}
