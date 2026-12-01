using Scrinia.Core;
using Scrinia.Mcp;

namespace Scrinia.Tests.Golden;

internal static class ArchiveCleanupFailureFixture
{
    public static async Task<(McpResponse Response, string? OperationId)> InvokeAsync(
        Func<Task<McpResponse>> invoke)
    {
        string? operationId = null;
        var prior = FileMemoryStore.WholeMemoryFaultInjector;
        FileMemoryStore.WholeMemoryFaultInjector = (point, id) =>
        {
            if (point != WholeMemoryFaultPoint.ArchiveCleanup || operationId is not null)
                return null;

            operationId = id;
            return new IOException("injected archive cleanup failure");
        };
        try
        {
            McpResponse response = await invoke();
            return (response, operationId);
        }
        finally
        {
            FileMemoryStore.WholeMemoryFaultInjector = prior;
        }
    }
}
