using Scrinia.Agent.Benchmarks;
using Scrinia.Core;

namespace Scrinia.LongMemEvalV2.Worker.Learning;

internal static class SnapshotPreparation
{
    // The staging tree is private and its MCP process has exited. Prepare the same
    // coordination files a read can open before binding every file into the receipt.
    // Parent directories are scopes too, even when they contain no memory directly.
    internal static void PrepareReadLocks(string workspace, CancellationToken ct)
    {
        var pending = new Stack<string>();
        pending.Push(PathRouter.ToStoreDir("local", workspace));
        while (pending.TryPop(out string? directory))
        {
            ct.ThrowIfCancellationRequested();
            PathSafety.RequireNoLinks(directory);
            string[] children = Directory.GetDirectories(directory);
            string lockPath = Path.Combine(directory, ".lock");
            PathSafety.RequireNoLinks(lockPath);
            using (FileLock.AcquireExclusive(lockPath, TimeSpan.FromSeconds(5))) { }
            foreach (string child in children)
            {
                PathSafety.RequireNoLinks(child);
                pending.Push(child);
            }
        }
        ct.ThrowIfCancellationRequested();
    }
}
