using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using ConsoleAppFramework;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using Scrinia.Core;
using Scrinia.Core.Embeddings;
using Scrinia.Core.Encoding;
using Scrinia.Core.Models;
using Scrinia.Core.Resilience;
using Scrinia.Core.Search;
using Scrinia.Commands.Hooks;
using Scrinia.Mcp;
using Spectre.Console;

namespace Scrinia.Commands;

public partial class ScriniaCommands
{
    /// <summary>Start the local MCP server over stdio.</summary>
    /// <param name="workspaceRoot">Workspace root for local memory store. Defaults to current working directory.</param>
    /// <param name="noAutoSetup">Skip the first-run embedding download; search falls back to BM25-only.</param>
    public Task<int> Serve(
        string? workspaceRoot = null,
        bool noAutoSetup = false,
        CancellationToken cancellationToken = default) =>
        ServeCoreAsync(workspaceRoot, noAutoSetup, static builder => builder.WithStdioServerTransport(), cancellationToken);

    internal async Task<int> ServeCoreAsync(string? workspaceRoot, bool noAutoSetup,
        Func<IMcpServerBuilder, IMcpServerBuilder> configureTransport, CancellationToken cancellationToken)
    {
        string root = WorkspaceSetup.ResolveRoot(workspaceRoot);
        OrphanStoreReporter.WarnOnOrphanStores(root);
        if (!noAutoSetup)
            await EnsureEmbeddingModelAsync(cancellationToken);

        // The transport runs outside a foreground lease. Each tool and resource admits its own request.
        await using var workspace = await OpenWorkspaceAsync(root, new(EnableMaintenance: true),
            holdOperation: false, ct: cancellationToken);

        // Load host configuration once. Its default recursive reload watcher can
        // otherwise open unrelated files anywhere beneath the process directory.
        var builder = Host.CreateApplicationBuilder(["--hostBuilder:reloadConfigOnChange=false"]);

        // MCP servers communicate via stdio; keep the log channel quiet so protocol
        // messages on stdout/stderr are not corrupted by host framework log output.
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);

        // Register the MCP server with stdio transport and our tool classes. The server
        // `instructions` field is read as guidance by tools-only CLIs (Codex/Copilot); prompts and
        // resources surface on clients that support them (Claude Code, Gemini, OpenCode).
        builder.Services.AddSingleton(workspace.Services);
        var server = builder.Services.AddMcpServer(options =>
        {
            options.ServerInstructions = ScriniaPrimer.McpInstructions;
            options.ServerInfo = new()
            {
                Name = "scri",
                Version = typeof(ScriniaCommands).Assembly
                    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                    ?.InformationalVersion.Split('+')[0] ?? "unknown",
            };
        });
        configureTransport(server)
            // Pass tool serializer options that source-gen the Dictionary<string,string[]> attribute params;
            // the trimmed single-file publish has no reflection fallback, so WithTools<>() would otherwise
            // throw NotSupportedException building the memory_* tools at startup.
            .WithTools<ScriniaMcpTools>(new ScriniaMcpTools(workspace.Services), ScriniaMcpTools.CreateToolSerializerOptions())
            .WithPrompts<ScriniaMcpPrompts>()
            .WithResources(new WorkspaceMemoryResources(workspace.Services));

        // RunAsync stops and disposes the host before the command closes the workspace.
        var host = builder.Build();
        await host.RunAsync(cancellationToken);
        return 0;
    }
}
