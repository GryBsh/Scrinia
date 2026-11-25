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
    public async Task<int> Serve(
        string? workspaceRoot = null,
        bool noAutoSetup = false,
        CancellationToken cancellationToken = default)
    {
        // Configure the single workspace-backed memory store used by the stdio server.
        WorkspaceSetup.Configure(workspaceRoot);
        OrphanStoreReporter.WarnOnOrphanStores(WorkspaceSetup.Root);

        // First-run convenience: if the embedding model isn't on disk yet, fetch it
        // before the MCP server starts up. Writes status to stderr only — stdout is
        // the JSON-RPC channel once the host begins. If download fails we degrade to
        // BM25-only search rather than blocking startup.
        if (!noAutoSetup)
            await EnsureEmbeddingModelAsync(cancellationToken);

        // Load CLI plugins (embeddings, etc.) — sets SearchContributorContext + MemoryEventSinkContext
        await EmbeddingsHost.LoadPluginsAsync(WorkspaceSetup.Root, cancellationToken);

        // B5 bounded background adapter: one single-flight Core maintenance
        // invocation via BackgroundWork.Fire. Scheduler shutdown is inner
        // (close admission, cancel and await its active invocation here);
        // the outer single global drain stays in Program.
        // The adapter never drains unrelated work and never touches plugins.
        // It is tracked on MaintenanceSchedulerHost so shutdown stays ordered.
        MaintenanceSchedulerHost.StartMaintenanceScheduler(WorkspaceSetup.Root);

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
        builder.Services
            .AddMcpServer(options =>
            {
                options.ServerInstructions = ScriniaPrimer.McpInstructions;
                options.ServerInfo = new()
                {
                    Name = "scri",
                    Version = typeof(ScriniaCommands).Assembly
                        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                        ?.InformationalVersion.Split('+')[0] ?? "unknown",
                };
            })
            .WithStdioServerTransport()
            // Pass tool serializer options that source-gen the Dictionary<string,string[]> attribute params;
            // the trimmed single-file publish has no reflection fallback, so WithTools<>() would otherwise
            // throw NotSupportedException building the memory_* tools at startup.
            .WithTools<ScriniaMcpTools>(ScriniaMcpTools.CreateToolSerializerOptions())
            .WithPrompts<ScriniaMcpPrompts>()
            .WithResources<ScriniaMcpResources>();

        var host = builder.Build();
        try
        {
            await host.RunAsync(cancellationToken);
            return 0;
        }
        finally
        {
            // Inner shutdown first: stop the bounded adapter (cancel and
            // await its active invocation) before Program's outer global
            // drain waits for unrelated background work.
            await MaintenanceSchedulerHost.StopMaintenanceSchedulerAsync();
        }
    }
}
