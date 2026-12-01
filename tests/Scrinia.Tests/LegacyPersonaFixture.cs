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
