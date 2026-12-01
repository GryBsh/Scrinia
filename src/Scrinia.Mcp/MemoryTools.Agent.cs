using Scrinia.Core;
using Scrinia.Core.Bundles;
using Scrinia.Core.Models;
using Scrinia.Mcp.SharedContracts;
using System.Text;
using System.Text.Json;

namespace Scrinia.Mcp;

public sealed partial class ScriniaMcpTools
{
    internal async Task<McpResponse> WriteAgentAsync(
        string subject, string[]? content, CancellationToken cancellationToken, string? description = null)
    {
        if (!FileEntityName.IsValid(subject))
            return ResponseBuilder.Error(
                "Invalid agent config name. Use letters, digits, '-', '_' or '.' only.",
                ErrorCodes.InvalidParameter,
                "Use a path like '/agent/profile' for the agent config.");
        if (content is not { Length: > 0 })
            return ResponseBuilder.Error("A reserved-path write requires non-empty content.", ErrorCodes.InvalidParameter);

        var store = CurrentStore;
        string agentDir = PathRouter.ToFileEntityDir("agent", store.WorkspaceRoot);
        if (!PathRouter.TryToFileEntityPath("agent", subject, store.WorkspaceRoot, out string filePath))
            return ResponseBuilder.Error("Invalid agent config name.", ErrorCodes.InvalidParameter);

        using WorkspaceLease lease = EnterFileEntityAdmission(store, mutation: true, cancellationToken);
        FileMemoryStore.EnsureGitIgnore(store.WorkspaceRoot);
        Directory.CreateDirectory(agentDir);
        var existingMeta = ReadSidecarMetaOrRefuse(filePath, ScriniaMcpJsonContext.Default.AgentFileMeta);
        cancellationToken.ThrowIfCancellationRequested();

        string body = string.Join("\n", content);
        string now = DateTimeOffset.UtcNow.ToString("o");
        var metadata = new AgentFileMeta(
            existingMeta?.CreatedAt ?? now,
            now,
            existingMeta?.SchemaVersion)
        {
            Description = description ?? existingMeta?.Description,
            Unknown = existingMeta?.Unknown is { } unknown
                ? new Dictionary<string, JsonElement>(unknown)
                : null
        };

        try
        {
            FileEntityMutationResult result = await PublishFileEntityAsync(
                "agent", subject, filePath, Path.ChangeExtension(filePath, ".meta.json"),
                Path.Combine(agentDir, "versions"), Encoding.UTF8.GetBytes(body),
                Encoding.UTF8.GetBytes(JsonSerializer.Serialize(metadata, ScriniaMcpJsonContext.Default.AgentFileMeta)),
                false, false, cancellationToken);
            return FileEntitySuccessResponse(
                result, $"Remembered: agent:{subject} ({FormatBytes(Encoding.UTF8.GetByteCount(body))}).",
                "stored", $"agent/{subject}").WithPath($"/agent/{subject}");
        }
        catch (WholeMemoryTransactionException exception)
        {
            return WholeMemoryFailureResponse(exception, $"agent/{subject}");
        }
    }

    internal async Task<McpResponse> AppendAgentAsync(
        string subject, string[]? content, CancellationToken cancellationToken, bool createIfMissing = false, string? description = null)
    {
        if (content is not { Length: > 0 })
            return ResponseBuilder.Error("A reserved-path append requires non-empty content.", ErrorCodes.InvalidParameter);

        var store = CurrentStore;
        if (!PathRouter.TryToFileEntityPath("agent", subject, store.WorkspaceRoot, out string filePath))
            return ResponseBuilder.Error("Invalid agent config name.", ErrorCodes.InvalidParameter);
        string directory = PathRouter.ToFileEntityDir("agent", store.WorkspaceRoot);
        var target = new FileEntityTarget("agent", subject, filePath,
            Path.ChangeExtension(filePath, ".meta.json"), Path.Combine(directory, "versions"));
        bool promoted = false;
        try
        {
            FileEntityMutationResult result = await new FileEntityTransactionCoordinator(store.WorkspaceRoot)
                .TransformAsync(target, async (current, ct) =>
                {
                    AgentFileMeta? existing = ReadSidecarSnapshotOrRefuse(
                        current.Meta, filePath, ScriniaMcpJsonContext.Default.AgentFileMeta);
                    RawFileEntityContent<AgentFileMeta> raw = await LoadRawAgentAsync(store, subject,
                        current.Body.Existed ? DecodeFileEntityBody(current.Body.Bytes) : null, existing, ct)
                        ?? (createIfMissing
                            ? new RawFileEntityContent<AgentFileMeta>("", existing, FileEntityContentSource.Disk)
                            : throw new FileNotFoundException($"Agent '{subject}' not found."));
                    promoted = raw.Source == FileEntityContentSource.LegacyAgent;
                    string now = DateTimeOffset.UtcNow.ToString("o");
                    AgentFileMeta metadata = raw.Metadata is { } prior
                        ? prior with
                        {
                            UpdatedAt = now,
                            Description = description ?? prior.Description,
                            Unknown = prior.Unknown is { } unknown ? new Dictionary<string, JsonElement>(unknown) : null
                        }
                        : new AgentFileMeta(now, now) { Description = description };
                    string updated = (raw.Body.Length == 0 ? "" : raw.Body + "\n") + string.Join("\n", content);
                    byte[] body = Encoding.UTF8.GetBytes(updated);
                    byte[] meta = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
                        metadata, ScriniaMcpJsonContext.Default.AgentFileMeta));
                    FileMemoryStore.EnsureGitIgnore(store.WorkspaceRoot);
                    return new FileEntityMutation(target.EntityKind, target.Name,
                        target.BodyPath, target.MetaPath, target.VersionsDirectory, body, meta, false, false,
                        sourceBodyToArchive: raw.SourceBodyToArchive);
                }, cancellationToken);
            if (promoted && result.Outcome is WholeMemoryOutcome.Created or WholeMemoryOutcome.Replaced)
            {
                using WorkspaceLease lease = EnterFileEntityAdmission(store, mutation: true, cancellationToken);
                MemoryAddress address = MemoryAddress.Parse($"/agent/{subject}");
                (string scope, string legacySubject) = store.ResolveAddress(address);
                store.Remove(address);
                store.DeleteArtifact(legacySubject, scope);
            }
            return FileEntitySuccessResponse(result,
                $"Appended to /agent/{subject}.", "appended", $"agent/{subject}");
        }
        catch (FileNotFoundException exception)
        {
            return ResponseBuilder.Error(exception.Message, ErrorCodes.NotFound,
                "remember({ path: '/agent/profile', description: 'Assistant role and behavior.', content: [...] })");
        }
        catch (WholeMemoryTransactionException exception)
        {
            return WholeMemoryFailureResponse(exception, $"agent/{subject}");
        }
    }

    internal async Task<McpResponse> ReadAgentAsync(string subject, CancellationToken cancellationToken)
    {
        if (!FileEntityName.IsValid(subject))
            return ResponseBuilder.Error("Invalid agent config name.", ErrorCodes.InvalidParameter);

        var store = CurrentStore;
        using WorkspaceLease lease = EnterFileEntityAdmission(store, mutation: false, cancellationToken);
        string path = $"/agent/{subject}";
        var matches = LegacyPersonaInventory.Enumerate(store, lease, cancellationToken)
            .Where(member => member.Address.Value.Equals(path, StringComparison.OrdinalIgnoreCase)).ToArray();
        var bodies = matches.Where(member => File.Exists(member.BodyPath)).ToArray();
        if (bodies.Length == 0)
            return ResponseBuilder.Error($"Agent '{subject}' not found.", ErrorCodes.NotFound);
        var preferred = bodies.Any(member => member.IsMarkdown) ? bodies.Where(member => member.IsMarkdown).ToArray() : bodies;
        if (preferred.Length > 1) preferred = preferred.Where(member => member.Address.Value == path).ToArray();
        if (preferred.Length != 1) return PersonaConflict();
        var selected = preferred[0];

        string? content;
        if (selected.IsMarkdown)
        {
            _ = ReadSidecarMeta(selected.BodyPath, ScriniaMcpJsonContext.Default.AgentFileMeta);
            content = await File.ReadAllTextAsync(selected.BodyPath, cancellationToken);
        }
        else if (InspectPersonaRecovery(store, lease, subject, cancellationToken) is { } recovery) return recovery;
        else if (selected.IsHistorical)
        {
            if (store is not FileMemoryStore files)
                return ResponseBuilder.Error("This store cannot verify historical persona recovery evidence.", ErrorCodes.NotSupported);
            string artifact = await LegacyPersonaInventory.ReadHistoricalArtifactAsync(files, lease, selected, cancellationToken);
            content = DecodeFileEntityBody(Scrinia.Core.Encoding.Nmp2Strategy.Instance.Decode(artifact));
        }
        else
        {
            using var historicalScopes = LegacyPersonaInventory.HoldNmpRecoveryBarrier(store, lease, includeCurrent: false, cancellationToken);
            // The shared factory suppresses first-use layout migration but uses the normal
            // recovery-checked artifact reader. Keep unrelated legacy trees in place on recall.
            using var nonMigrating = store is FileMemoryStore && StoreLayoutMigration.NeedsMigration(store.WorkspaceRoot)
                ? FileMemoryStore.CreateShared(store.WorkspaceRoot) : null;
            content = (await LoadRawAgentAsync(nonMigrating ?? store, Path.GetFileNameWithoutExtension(selected.BodyPath),
                null, null, cancellationToken))?.Body;
        }
        if (content is null) return ResponseBuilder.Error($"Agent '{subject}' not found.", ErrorCodes.NotFound);
        SessionBudget.RecordAccess(selected.Address.Value, content.Length);
        var response = matches.Length > 1
            ? ResponseBuilder.SuccessWithWarning(content).WithInfo(LegacyPersonaInventory.Retired, LegacyPersonaInventory.Overlap)
            : ResponseBuilder.Success(content).WithInfo(LegacyPersonaInventory.Retired);
        return response.WithPath(selected.Address.Value).WithAction("loaded");
    }

    internal McpResponse ListAgents()
    {
        var store = CurrentStore;
        using WorkspaceLease lease = EnterFileEntityAdmission(store, mutation: false, CancellationToken.None);
        var groups = LegacyPersonaInventory.Enumerate(store, lease, CancellationToken.None)
            .GroupBy(member => member.Address.Value, StringComparer.OrdinalIgnoreCase);
        var lines = new List<string> { LegacyPersonaInventory.Retired };
        foreach (var group in groups)
        {
            string conflict = group.Count() > 1 ? ", conflict" : "";
            foreach (var member in group)
            {
                string? description = member.IsMarkdown && member.MetaPath is not null
                    ? ReadSidecarMeta(member.BodyPath, ScriniaMcpJsonContext.Default.AgentFileMeta)?.Description : null;
                string representation = member.IsHistorical
                    ? Path.GetRelativePath(Path.Combine(store.WorkspaceRoot, ".scrinia"), member.BodyPath).Replace('\\', '/')
                    : Path.GetExtension(member.BodyPath);
                lines.Add($"- {member.Address} ({representation}{conflict})" + FileEntityDescriptionSuffix(description));
            }
        }
        return ResponseBuilder.Success(string.Join('\n', lines)).WithAction("listed");
    }

    private static bool IsOwnedPersonaArchive(string file, string name)
    {
        string extension = file.EndsWith(".meta.json", StringComparison.OrdinalIgnoreCase) ? ".meta.json" : ".md";
        if (!file.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) return false;
        string stem = file[..^extension.Length];
        int separator = stem.LastIndexOf('_');
        if (separator != name.Length || !stem.StartsWith(name, StringComparison.Ordinal)) return false;
        // Historical numeric stamps and current date-time stamps (including collision suffixes)
        // contain only decimal groups. An arbitrary suffix does not prove archive ownership.
        return stem[(separator + 1)..].Split('-').All(part => part.Length > 0 && part.All(char.IsAsciiDigit));
    }

    private static McpResponse? InspectPersonaRecovery(IMemoryStore store, WorkspaceLease lease, string subject, CancellationToken ct)
    {
        var pending = new FileEntityTransactionCoordinator(store.WorkspaceRoot).InspectPendingEvidence(
            lease, PathRouter.ToFileEntityDir("agent", store.WorkspaceRoot), "agent", subject, ct);
        return pending is null ? null : FileEntityFailureResponse(pending, $"agent/{subject}");
    }

    private static McpResponse PersonaConflict() => ResponseBuilder.Error(
        "More than one legacy persona representation matches this address.", LegacyPersonaInventory.Conflict,
        LegacyPersonaInventory.Resolution);

    internal async Task<McpResponse> DeleteAgentAsync(string subject, CancellationToken cancellationToken)
    {
        if (!FileEntityName.IsValid(subject))
            return ResponseBuilder.Error("Invalid agent config name.", ErrorCodes.InvalidParameter);

        var store = CurrentStore;
        using WorkspaceLease lease = LegacyPersonaInventory.EnterDeletion(store, cancellationToken);
        var matches = LegacyPersonaInventory.Enumerate(store, lease, cancellationToken)
            .Where(member => member.Address.Value.Equals("/agent/" + subject, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length > 1) return PersonaConflict();
        if (matches.Length == 0)
            return ResponseBuilder.Error($"Agent '{subject}' not found.", ErrorCodes.NotFound);
        var member = matches[0];
        if (!member.IsHistorical)
        {
            // Exclusive workspace admission keeps the verified directories stable through deletion.
            using var competingScopes = LegacyPersonaInventory.HoldNmpRecoveryBarrier(store, lease,
                includeCurrent: member.IsMarkdown, cancellationToken);
        }
        if (!member.IsMarkdown)
        {
            if (InspectPersonaRecovery(store, lease, subject, cancellationToken) is { } recovery) return recovery;
            if (store is not FileMemoryStore files)
                return ResponseBuilder.Error("This store does not support deletion under workspace admission.", ErrorCodes.NotSupported);
            if (member.IsHistorical)
                return ResponseBuilder.Error("This historical layout has no supported in-place deletion transaction.",
                    ErrorCodes.NotSupported, "Back up the full workspace and resolve the historical persona manually.");
            files.DeleteShared(lease, member.Address, cancellationToken);
            return ResponseBuilder.Success($"Forgot {member.Address}.").WithAction("forgotten")
                .WithPath(member.Address.Value).WithFileChanges().WithPersistedIdentity(member.Address.Value);
        }

        string filePath = member.BodyPath;
        string name = Path.GetFileNameWithoutExtension(filePath);
        string metaPath = Path.ChangeExtension(filePath, ".meta.json");
        string versionsDir = Path.Combine(Path.GetDirectoryName(filePath)!, "versions");
        string[] versionPaths = Directory.Exists(versionsDir)
            ? Directory.EnumerateFiles(versionsDir, name + "_*")
                .Where(path => IsOwnedPersonaArchive(Path.GetFileName(path), name))
                .ToArray()
            : [];
        try
        {
            var target = new FileEntityTarget("agent", name, filePath, metaPath, versionsDir);
            FileEntityMutationResult result = await new FileEntityTransactionCoordinator(store.WorkspaceRoot)
                .TransformUnderAdmissionAsync(target, (_, _) => ValueTask.FromResult(
                    new FileEntityMutation("agent", name, filePath, metaPath, versionsDir, [], [], true, true, versionPaths)),
                    lease, cancellationToken);
            return FileEntitySuccessResponse(result, $"Forgot {member.Address}.", "forgotten", $"agent/{name}")
                .WithPath(member.Address.Value);
        }
        catch (WholeMemoryTransactionException exception)
        {
            return WholeMemoryFailureResponse(exception, $"agent/{name}");
        }
    }
}
