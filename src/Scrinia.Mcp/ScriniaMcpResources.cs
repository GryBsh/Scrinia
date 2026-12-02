using System.ComponentModel;
using System.Text;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Scrinia.Core;
using Scrinia.Core.Encoding;
using Scrinia.Core.Models;

namespace Scrinia.Mcp;

/// <summary>
/// MCP resources exposed by the Scrinia server. Lets a stored memory be pulled into context as an
/// attachment via an <c>@</c>-mention on clients that honor MCP resources (Claude Code, OpenCode).
/// Tools-only clients (Codex, Copilot) ignore resources — they reach memories through the tools and
/// the MCP server's <c>instructions</c> field instead.
///
/// <para>Read-only: the resource resolves a memory name/path to its decoded text using the same
/// store + NMP/2 decode path the <c>recall</c>/<c>show</c> tool uses.</para>
/// </summary>
[McpServerResourceType]
public sealed class ScriniaMcpResources
{
    internal const string Template = "scrinia://memory/{name}";
    internal const string ResourceName = "scrinia-memory";
    internal const string MimeType = "text/markdown";
    internal const string ResourceDescription = "Read a stored Scrinia memory by its name/path (as shown by list, " +
        "e.g. 'session-notes' or '/api/auth-flow').";
    internal const string NameDescription = "Memory name or qualified path to read.";

    [McpServerResource(UriTemplate = Template, Name = ResourceName, MimeType = MimeType), Description(ResourceDescription)]
    public static Task<string> ReadMemory(
        [Description(NameDescription)] string? name,
        CancellationToken cancellationToken = default) =>
        ReadMemory(MemoryStoreContext.Current, new ScriniaMcpTools(), name, cancellationToken);

    internal static async Task<string> ReadMemory(IMemoryStore? store, ScriniaMcpTools tools, string? name, CancellationToken cancellationToken)
    {
        if (!ScriniaMcpTools.TryParseLogicalAddress(name, out var address, out var addressError))
            throw new McpException($"[{addressError.ErrorCode}] {addressError.Error}");

        if (store is null)
            throw new InvalidOperationException("No memory store configured for this request.");

        if (RetiredPersonaPolicy.TargetsPersonaStorage(address))
        {
            var response = await new ReservedPathDispatcher(tools).DispatchAsync(ReservedPathOperation.ReadResource, address,
                new ReservedPathRequest(null, null, false, false), cancellationToken);
            if (response!.IsError) throw new McpException($"[{response.ErrorCode}] {response.Error}");
            return string.Join("\n", response.Info ?? []) + "\n\n" + response.Content;
        }

        // Same resolution + decode path as the show/recall tool: resolve to the NMP/2 artifact,
        // then decode to the original UTF-8 text. Translate a missing memory into a clean MCP error
        // rather than leaking a FileNotFoundException.
        string artifact;
        try
        {
            artifact = await store.ReadArtifactAsync(address, cancellationToken);
        }
        catch (FileNotFoundException)
        {
            throw new McpException($"Memory '{name}' not found.");
        }

        byte[] bytes = Nmp2Strategy.Instance.Decode(artifact);
        return Encoding.UTF8.GetString(bytes);
    }

}
