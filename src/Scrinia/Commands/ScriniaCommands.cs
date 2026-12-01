using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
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
using Scrinia.Core.Search;
using Scrinia.Commands.Hooks;
using Scrinia.Mcp;
using Scrinia.Services;
using Spectre.Console;

namespace Scrinia.Commands;

public partial class ScriniaCommands
{
    internal WorkspaceRuntimeOverrides? RuntimeOverrides { get; init; }

    private async Task<CommandWorkspace> OpenWorkspaceAsync(string? root, WorkspaceRuntimeOptions options,
        bool holdOperation = true, Func<IMemoryStore, CancellationToken, ValueTask<bool>>? prepareEmbeddings = null,
        CancellationToken ct = default)
    {
        var runtime = await WorkspaceRuntimeFactory.OpenAsync(root, options, RuntimeOverrides, prepareEmbeddings, ct);
        try
        {
            return new CommandWorkspace(runtime, holdOperation ? runtime.Services.Operations.Enter(ct) : null);
        }
        catch
        {
            await CloseRuntimeAsync(runtime);
            throw;
        }
    }

    private sealed class CommandWorkspace(WorkspaceRuntime runtime, WorkspaceOperationLease? operation) : IAsyncDisposable
    {
        internal WorkspaceRuntime Runtime => runtime;
        internal WorkspaceServices Services => runtime.Services;
        internal CancellationToken Token => operation?.CancellationToken ??
            throw new InvalidOperationException("This workspace admits operations individually.");

        public async ValueTask DisposeAsync()
        {
            operation?.Dispose();
            await CloseRuntimeAsync(runtime);
        }
    }

    private static async Task CloseRuntimeAsync(WorkspaceRuntime runtime)
    {
        RuntimeShutdownResult result;
        try
        {
            result = await runtime.ShutdownAsync(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(2));
        }
        catch (Exception)
        {
            // Cleanup can fail after a durable write. Preserve the command's result or original exception.
            Console.Error.WriteLine("[scrinia:warn] Workspace cleanup failed.");
            return;
        }
        if (!result.Completed)
            Console.Error.WriteLine(
                "[scrinia:warn] Background and derived-cache work did not finish within 10s and was cancelled. " +
                "Authoritative memories are preserved; semantic indexes and facts caches may rebuild on the next write or `scri reindex`.");
    }

    private static void WriteJson<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo)
    {
        Console.Write(JsonSerializer.Serialize(value, typeInfo));
        Console.WriteLine();
    }

    private static void WriteJsonError(string message, MemoryError? error = null, string? code = null)
    {
        WriteJson(new CliErrorOutput(message, error?.Category.ToString(), code ?? error?.Code,
            error?.Field, error?.Limit, error?.Actual), CliJsonContext.Default.CliErrorOutput);
    }

    /// <summary>Parses one CLI memory argument into a canonical persistent address.</summary>
    private static bool TryGetPersistentAddress(string raw, bool json, out MemoryAddress address)
    {
        address = default;
        string input = raw?.Trim() ?? "";
        if (LooksLikeUri(input))
            return EmitAddressError(new MemoryError(
                MemoryErrorCategory.UnsupportedInputForm, MemoryErrorCodes.UnsupportedInputForm,
                "Only logical memory addresses are supported; URI inputs are not accepted.", "address"), json);

        string canonical = MemoryNaming.CanonicalizeEphemeralAlias(input);
        if (!canonical.StartsWith('/') && !canonical.StartsWith('~')) canonical = "/" + canonical;
        if (!MemoryAddress.TryParse(canonical, out address, out MemoryAddressError parseError))
            return EmitAddressError(new MemoryError(
                parseError.Category, parseError.Code, parseError.Message, parseError.Field,
                parseError.Limit, parseError.Actual), json);

        if (address.Kind == MemoryAddressKind.Ephemeral)
            return EmitAddressError(new MemoryError(
                MemoryErrorCategory.ForbiddenAddressKind, MemoryErrorCodes.ForbiddenAddressKind,
                $"'{address}' names an ephemeral memory. Ephemeral memories are not available to the CLI; use a persistent path.",
                "address"), json);

        return true;
    }

    private static bool EmitAddressError(MemoryError error, bool json)
    {
        if (json) WriteJsonError(error.Message, error);
        else AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(FormatCliError(error))}");
        return false;
    }

    private static bool LooksLikeUri(string input) =>
        input.Contains("://", StringComparison.Ordinal) || input.StartsWith("//", StringComparison.Ordinal) ||
        input.Contains('?') || input.Contains('#');

    /// <summary>
    /// Human-facing rendering of an error envelope: the message, then one indented bullet per
    /// <see cref="McpResponse.ActionNeeded"/> entry.
    /// </summary>
    /// <remarks>
    /// The recovery hints are the difference between "not found" and "not found — here is how to
    /// find it", so the terminal must not drop them. They are deliberately absent from the
    /// <c>--json</c> path: <see cref="CliErrorOutput"/> is the shared machine-readable error
    /// envelope for every command, and its single <c>error</c> field stays a clean message rather
    /// than carrying embedded newlines and bullet prose.
    /// </remarks>
    internal static string FormatCliError(McpResponse r, MemoryError? error = null)
    {
        string message = r.Error ?? "unknown error";
        if (error is not null)
            message = FormatCliError(error);
        if (r.ActionNeeded is not { Length: > 0 })
        {
            return AddTransactionDetails(r, message);
        }

        var sb = new System.Text.StringBuilder(message);
        foreach (string hint in r.ActionNeeded)
            sb.Append("\n  - ").Append(hint);
        return AddTransactionDetails(r, sb.ToString());
    }

    private static string AddTransactionDetails(McpResponse response, string message)
    {
        if (response.ErrorCode is not (ErrorCodes.DurableWriteFailed or ErrorCodes.RecoveryRequired))
            return message;
        var details = new System.Text.StringBuilder(message);
        if (response.OperationId is not null) details.Append("\n  operationId=").Append(response.OperationId);
        if (response.Scope is not null) details.Append(" scope=").Append(response.Scope);
        if (response.JournalPath is not null) details.Append(" journalPath=").Append(response.JournalPath);
        return details.ToString();
    }

    internal static string FormatCliError(MemoryError error)
    {
        var details = new System.Text.StringBuilder(error.Message)
            .Append("\n  category=").Append(error.Category)
            .Append(" code=").Append(error.Code);
        if (error.Field is not null) details.Append(" field=").Append(error.Field);
        if (error.Limit is not null) details.Append(" limit=").Append(error.Limit);
        if (error.Actual is not null) details.Append(" actual=").Append(error.Actual);
        return details.ToString();
    }

    /// <summary>
    /// Writes a response envelope in its status-appropriate colour and returns the process exit
    /// code. Every non-JSON envelope print goes through here: printing a warning in green and
    /// returning 0 reported "matched nothing" as success on four separate commands.
    /// </summary>
    private static int RenderEnvelope(McpResponse response, string yaml)
    {
        string colour = response.IsWarning ? "yellow" : "green";
        AnsiConsole.MarkupLine($"[{colour}]{Markup.Escape(yaml)}[/]");
        return response.IsWarning ? 1 : 0;
    }

    /// <summary>
    /// The single definition of the <c>invalid_write_content</c> memory error, applied when a
    /// write response carries an <c>InvalidParameter</c> error code. <paramref name="appendOnly"/>
    /// restricts it to <c>append</c> responses (the only write whose InvalidParameter is a content
    /// issue); the <c>store</c> command passes false so every InvalidParameter write is classified.
    /// </summary>
    private static MemoryError? ClassifyWriteError(McpResponse r, bool appendOnly, string action)
    {
        if (r.ErrorCode != ErrorCodes.InvalidParameter) return null;
        if (appendOnly && action != "append") return null;
        return new MemoryError(MemoryErrorCategory.InvalidWriteContent, "invalid_write_content",
            r.Error ?? "invalid write content");
    }

    // ── MCP-passthrough commands ────────────────────────────────────────────
    //
    // Each of the six commands below wires the CLI directly into the same
    // ScriniaMcpTools handler that the MCP server invokes. Output is the raw
    // YAML response (terminal-friendly when read by humans, parseable by tools);
    // --json wraps the response in CliMcpOutput so callers get a stable shape.

    internal static int EmitMcpResult(McpResponse r, bool json, string action)
    {
        // A warning envelope means the command completed without doing what was asked — an empty
        // import, an entity that matched nothing, an update specifying no changes. Exiting 0 for
        // that reported a no-op as success to any script gating on this command.
        bool failed = r.IsError || r.IsWarning;

        if (json)
        {
            if (r.IsError && r.ErrorCode == ErrorCodes.RecoveryBlocked)
            {
                WriteJson(new CliMcpOutput(action, r.Status, r.ToYaml()), CliJsonContext.Default.CliMcpOutput);
                return 1;
            }

            if (r.IsError)
            {
                if (r.ErrorCode is ErrorCodes.DurableWriteFailed or ErrorCodes.RecoveryRequired ||
                    action == "multi-memory")
                {
                    WriteJson(new CliMcpOutput(action, r.Status, r.ToYaml()),
                        CliJsonContext.Default.CliMcpOutput);
                    return 1;
                }
                MemoryError? writeError = ClassifyWriteError(r, true, action);
                WriteJsonError(r.Error ?? "unknown error", writeError, r.ErrorCode);
                return 1;
            }

            // Successful and warning envelopes retain the MCP payload for callers that need its
            // structured details. Errors use the common CLI error contract instead.
            WriteJson(new CliMcpOutput(action, r.Status, r.ToYaml()), CliJsonContext.Default.CliMcpOutput);
        }
        else
        {
            if (r.IsError)
            {
                MemoryError? writeError = ClassifyWriteError(r, true, action);
                AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(FormatCliError(r, writeError))}");
                return 1;
            }
            // Pass YAML straight through — same pattern as Show.
            string yaml = r.ToYaml();
            Console.Write(yaml);
            if (!yaml.EndsWith('\n')) Console.WriteLine();
        }
        return failed ? 1 : 0;
    }

    /// <summary>Renders the recovery-blocked envelope without changing the command's ordinary
    /// error classification or JSON contract.</summary>
    internal static int EmitRecoveryBlocked(RestoreRecoveryException exception, bool json, string action)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (exception.DiscoveryBlock is { } block)
        {
            string reason = FormatRecoveryReason(block.Reason);
            string evidencePath = block.Operation == RecoveryOperation.FileEntity
                ? Path.GetFileName(block.EvidencePath)
                : block.EvidencePath;
            string evidenceKind = block.Operation switch
            {
                RecoveryOperation.Restore => "restore journal",
                RecoveryOperation.Append => "append journal",
                RecoveryOperation.FileEntity => "file-entity recovery evidence",
                _ => "recovery evidence"
            };
            string detail = block.Reason == RecoveryBlockReason.UnsupportedVersion && block.UnsupportedVersion is { } version
                ? $"{evidenceKind} version {version} is newer than this build supports (1)."
                : $"{evidenceKind} is {reason}.";
            string retention = block.Operation == RecoveryOperation.Restore &&
                block.Reason == RecoveryBlockReason.UnsupportedVersion
                ? $"The journal was left unchanged at '{evidencePath}'. Upgrade scri, then retry the operation."
                : block.Operation == RecoveryOperation.Restore
                    ? "No files were changed and the journal was retained. Inspect or restore it with a compatible scri build, then retry."
                    : "No files were changed and the retained evidence must be resolved before retry.";
            string recoveryAction = block.Operation == RecoveryOperation.Restore
                ? "Resolve the retained restore journal for the named topic scope, then retry."
                : "Resolve the retained recovery evidence for the named topic scope, then retry.";
            McpResponse typedResponse = ResponseBuilder.Error(
                    $"Recovery is blocked for topic scope '{block.Scope}': {detail} " +
                    $"The retained evidence is at '{evidencePath}'. {retention}",
                    ErrorCodes.RecoveryBlocked,
                    recoveryAction)
                .WithRecovery(block.Scope, evidencePath)
                .WithReason(reason);
            if (!block.OperationId.Equals("unknown", StringComparison.OrdinalIgnoreCase))
                typedResponse = typedResponse.WithOperationId(block.OperationId);
            return EmitMcpResult(typedResponse, json, action);
        }

        string fallbackReason = exception.Failure switch
        {
            RestoreRecoveryFailure.UnsupportedVersion => "unsupportedVersion",
            RestoreRecoveryFailure.MalformedOrIntegrityFailed => "malformed",
            RestoreRecoveryFailure.ReplayIoFailed => "replayIoFailed",
            _ => "unknown"
        };
        string error = exception.Failure switch
        {
            RestoreRecoveryFailure.UnsupportedVersion =>
                $"Recovery is blocked for topic scope '{exception.Scope}': restore journal version {exception.UnsupportedVersion?.ToString() ?? "unknown"} is newer than this build supports (1). The journal was left unchanged at '{exception.JournalPath}'. Upgrade scri, then retry the operation.",
            RestoreRecoveryFailure.MalformedOrIntegrityFailed =>
                $"Recovery is blocked for topic scope '{exception.Scope}': restore journal '{exception.JournalPath}' is malformed or failed integrity verification. No files were changed and the journal was retained. Inspect or restore the journal with a compatible scri build, then retry.",
            _ =>
                $"Recovery could not complete for topic scope '{exception.Scope}'; the journal remains at '{exception.JournalPath}' and access is blocked until retry succeeds. Check permissions and free disk space, then retry."
        };
        var response = ResponseBuilder.Error(
            error,
            ErrorCodes.RecoveryBlocked,
            "Resolve the retained restore journal for the named topic scope, then retry.");
        response = response
            .WithRecovery(exception.Scope, exception.JournalPath)
            .WithReason(fallbackReason);
        string yaml = response.ToYaml();

        if (json)
            WriteJson(new CliMcpOutput(action, response.Status, yaml), CliJsonContext.Default.CliMcpOutput);
        else
            Console.Write(yaml);
        return 1;
    }

    private static string FormatRecoveryReason(RecoveryBlockReason reason) => reason switch
    {
        RecoveryBlockReason.UnsupportedVersion => "unsupportedVersion",
        RecoveryBlockReason.ReplayIoFailed => "replayIoFailed",
        RecoveryBlockReason.WrongScope => "wrongScope",
        RecoveryBlockReason.Malformed => "malformed",
        RecoveryBlockReason.Unsafe => "unsafe",
        RecoveryBlockReason.Ambiguous => "ambiguous",
        RecoveryBlockReason.Inconsistent => "inconsistent",
        _ => "unknown"
    };

    /// <summary>Print the embedded agent guide.</summary>
    /// <param name="json">Output as JSON instead of raw markdown.</param>
    public Task<int> Guide(
        bool json = false,
        CancellationToken cancellationToken = default)
    {
        string guide = EmbeddedPrompts.LoadGuide()
            ?? throw new InvalidOperationException("Built-in guide not found in embedded resources");
        if (json)
        {
            string yaml = ResponseBuilder.SuccessUntruncated(guide).WithAction("guide").ToYaml();
            WriteJson(new CliMcpOutput("guide", "success", yaml), CliJsonContext.Default.CliMcpOutput);
        }
        else
        {
            Console.Write(guide);
            if (!guide.EndsWith('\n')) Console.WriteLine();
        }
        return Task.FromResult(0);
    }

    /// <summary>Restore saved agent context.</summary>
    /// <param name="workspaceRoot">Workspace root for .scrinia store. Defaults to cwd.</param>
    /// <param name="json">Output as JSON instead of formatted text.</param>
    /// <param name="hook">Output the agent-CLI SessionStart hook envelope.</param>
    /// <param name="client">Hook client: codex, claude, opencode, or copilot; used with --hook.</param>
    public async Task<int> Restore(
        string? workspaceRoot = null,
        bool json = false,
        bool hook = false,
        string? client = null,
        CancellationToken cancellationToken = default)
    {
        string root = WorkspaceSetup.ResolveRoot(workspaceRoot);
        OrphanStoreReporter.WarnOnOrphanStores(root);
        await using var workspace = await OpenWorkspaceAsync(root, new(), ct: cancellationToken);

        var tools = new ScriniaMcpTools(workspace.Services);
        McpResponse response;
        try
        {
            response = await tools.Restore(workspace.Token);
        }
        catch (Scrinia.Core.Bundles.BundleImportException exception)
        {
            return EmitBundleFailure(exception, json, "restore");
        }
        catch (RestoreRecoveryException exception)
        {
            return EmitRecoveryBlocked(exception, json, "restore");
        }

        if (hook)
        {
            // Client-tailored restore payload (terser framing for Claude, bare payload for
            // envelope-less clients). The agent CLI injects additionalContext into the model's
            // context off-transcript; no --client → the frozen reference shape.
            Console.WriteLine(HintCommand.FormatRestoreHook(response.ToYaml(), HintCommand.ParseClient(client)));
            return 0;
        }

        return EmitMcpResult(response, json, "restore");
    }

    /// <summary>Outcome of classifying one comma-separated path segment from a files argument:
    /// whether it resolved to a file, and the absolute paths it expanded to.</summary>
    private sealed record FileArgResolution(string Source, bool Resolved, IReadOnlyList<string> Paths);

    /// <summary>
    /// The single definition of how a comma-separated <c>files</c> argument is scanned: each
    /// segment is a glob (contains <c>*</c>/<c>?</c>) or a plain path; a glob expands to the files
    /// in an existing directory, a plain path resolves only if it exists. <see cref="ResolveFiles"/>
    /// and <see cref="CollectUnresolvedPaths"/> are the two inverse projections of this scan.
    /// </summary>
    private static List<FileArgResolution> ScanFilesArg(string filesArg) =>
        filesArg.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(segment =>
            {
                if (segment.Contains('*') || segment.Contains('?'))
                {
                    string directory = Path.GetDirectoryName(segment) ?? ".";
                    string pattern = Path.GetFileName(segment);
                    if (Directory.Exists(directory))
                    {
                        string[] matches = Directory.GetFiles(directory, pattern);
                        return new FileArgResolution(segment, matches.Length > 0, matches);
                    }
                }
                else if (File.Exists(segment))
                {
                    return new FileArgResolution(segment, true, [Path.GetFullPath(segment)]);
                }
                return new FileArgResolution(segment, false, Array.Empty<string>());
            })
            .ToList();

    private static List<string> ResolveFiles(string filesArg) =>
        ScanFilesArg(filesArg)
            .Where(r => r.Resolved)
            .SelectMany(r => r.Paths)
            .ToList();
}
