using System.ComponentModel;
using ModelContextProtocol.Server;
using Scrinia.Core;

namespace Scrinia.Mcp;

/// <summary>The memory resource bound to one workspace runtime.</summary>
[McpServerResourceType]
internal sealed class WorkspaceMemoryResources(WorkspaceServices services)
{
    [McpServerResource(UriTemplate = ScriniaMcpResources.Template, Name = ScriniaMcpResources.ResourceName,
        MimeType = ScriniaMcpResources.MimeType), Description(ScriniaMcpResources.ResourceDescription)]
    public async Task<string> ReadMemory(
        [Description(ScriniaMcpResources.NameDescription)] string? name,
        CancellationToken cancellationToken = default)
    {
        using var operation = services.Operations.Enter(cancellationToken);
        return await ScriniaMcpResources.ReadMemory(services.Store, new ScriniaMcpTools(services), name, operation.CancellationToken);
    }
}
