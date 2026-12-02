using Scrinia.Core;
using Scrinia.Core.Bundles;
using Scrinia.Core.Models;
using Scrinia.Mcp.SharedContracts;

namespace Scrinia.Mcp;

public sealed partial class ScriniaMcpTools
{
    internal McpResponse? CheckPersonaAuthoring(string operation, MemoryAddress address,
        CancellationToken ct, MemoryAddress? destination = null)
    {
        if (!RetiredPersonaPolicy.ForbidsAuthoring(operation, address, destination)) return null;
        var entities = RetiredPersonaPolicy.FileEndpoints(address, destination);
        if (entities.Any(entity => !FileEntityName.IsValid(entity.Name)))
            return ResponseBuilder.Error("Invalid reserved file entity name.", ErrorCodes.InvalidParameter);

        var store = CurrentStore;
        try
        {
            using WorkspaceLease lease = EnterFileEntityAdmission(store, mutation: false, ct);
            if (!lease.CapturedAbsentWorkspace)
            {
                RetiredPersonaPolicy.VerifyOrdinaryLinkPeer(store, lease, address, destination, ct);
                using var barrier = LegacyPersonaInventory.HoldNmpRecoveryBarrier(store, lease, includeCurrent: true, ct);
                var coordinator = new FileEntityTransactionCoordinator(store.WorkspaceRoot);
                foreach (var (kind, name) in entities)
                {
                    var pending = coordinator.InspectPendingEvidence(lease, PathRouter.ToFileEntityDir(kind, store.WorkspaceRoot), kind, name, ct);
                    if (pending is not null) return FileEntityFailureResponse(pending, $"{kind}/{name}");
                }
            }
        }
        catch (RestoreRecoveryException exception) { return RecoveryBlockedResponse(exception); }
        catch (AppendStoreException exception) when (exception.Code == AppendStoreErrorCode.RecoveryRequired && exception.Recovery is not null)
        {
            return AppendRecoveryBlockedResponse(exception, exception.DiscoveryBlock?.Scope ?? "local:agent");
        }
        catch (BundleImportException exception)
        {
            return ResponseBuilder.Error(exception, "Resolve retained bundle recovery evidence before retrying.");
        }
        return ResponseBuilder.Error(RetiredPersonaPolicy.Message, RetiredPersonaPolicy.ErrorCode);
    }

    internal async Task<McpResponse> ReadAgentAsync(string subject, bool fullResource, CancellationToken cancellationToken)
    {
        if (!FileEntityName.IsValid(subject))
            return ResponseBuilder.Error("Invalid agent config name.", ErrorCodes.InvalidParameter);

        var store = CurrentStore;
        using WorkspaceLease lease = EnterFileEntityAdmission(store, mutation: false, cancellationToken);
        string path = $"/agent/{subject}";
        LegacyPersonaMember[] FindMatches() => LegacyPersonaInventory.Enumerate(store, lease, cancellationToken)
            .Where(member => member.Address.Value.Equals(path, StringComparison.OrdinalIgnoreCase)).ToArray();

        var matches = FindMatches();
        if (matches.All(member => member.IsMarkdown && !File.Exists(member.BodyPath)))
        {
            if (RecoverAbsentPersona(store, lease, subject, cancellationToken) is { } failure) return failure;
            matches = FindMatches();
        }
        if (matches.Any(member => member.IsMarkdown && File.Exists(member.BodyPath)))
        {
            string directory = PathRouter.ToFileEntityDir("agent", store.WorkspaceRoot);
            string lockPath = Path.Combine(directory, ".lock");
            if (!PathContainment.IsWithin(directory, lockPath)) throw new ScopeContainmentException("agent");
            using var entityLock = FileLock.AcquireExclusive(lockPath, TimeSpan.FromSeconds(5), cancellationToken);
            matches = FindMatches();
            var markdown = matches.Where(member => member.IsMarkdown).ToArray();
            var bodies = markdown.Where(member => File.Exists(member.BodyPath)).ToArray();
            if (bodies.Length > 0)
            {
                var selected = SelectBody(bodies);
                if (selected is null) return PersonaConflict();

                // Journal names match case-insensitively. Distinct physical spellings
                // require inspection only, even when the caller named one body exactly.
                var coordinator = new FileEntityTransactionCoordinator(store.WorkspaceRoot);
                var pending = markdown.Length > 1
                    ? coordinator.InspectPendingEvidenceUnderLock(directory, "agent", subject, cancellationToken)
                    : coordinator.RecoverPendingEvidence(directory, "agent", subject, cancellationToken);
                if (pending is not null) return FileEntityFailureResponse(pending, $"agent/{subject}");

                // A prepared rollback can restore an absent Markdown predecessor.
                matches = FindMatches();
                var recovered = matches.Where(member => member.IsMarkdown && File.Exists(member.BodyPath)).ToArray();
                if (recovered.Length > 0)
                {
                    selected = SelectBody(recovered);
                    if (selected is null) return PersonaConflict();
                    _ = ReadSidecarMeta(selected.BodyPath, ScriniaMcpJsonContext.Default.AgentFileMeta);
                    return Loaded(selected, await File.ReadAllTextAsync(selected.BodyPath, cancellationToken));
                }
            }
        }

        var nmp = matches.Where(member => !member.IsMarkdown && File.Exists(member.BodyPath)).ToArray();
        if (nmp.Length == 0)
            return ResponseBuilder.Error($"Agent '{subject}' not found.", ErrorCodes.NotFound);
        var source = SelectBody(nmp);
        if (source is null) return PersonaConflict();
        if (InspectPersonaRecovery(store, lease, subject, cancellationToken) is { } recovery) return recovery;
        string? content;
        if (source.IsHistorical)
        {
            if (store is not FileMemoryStore files)
                return ResponseBuilder.Error("This store cannot verify historical persona recovery evidence.", ErrorCodes.NotSupported);
            string artifact = await LegacyPersonaInventory.ReadHistoricalArtifactAsync(files, lease, source, cancellationToken);
            content = DecodeFileEntityBody(Scrinia.Core.Encoding.Nmp2Strategy.Instance.Decode(artifact));
        }
        else
        {
            using var historicalScopes = LegacyPersonaInventory.HoldNmpRecoveryBarrier(store, lease, includeCurrent: false, cancellationToken);
            // The shared factory suppresses first-use layout migration but uses the normal
            // recovery-checked artifact reader. Keep unrelated legacy trees in place on recall.
            using var nonMigrating = store is FileMemoryStore && StoreLayoutMigration.NeedsMigration(store.WorkspaceRoot)
                ? FileMemoryStore.CreateShared(store.WorkspaceRoot, _services?.BackgroundWork ?? BackgroundWork.LegacyGroup) : null;
            content = (await LoadRawAgentAsync(nonMigrating ?? store, Path.GetFileNameWithoutExtension(source.BodyPath),
                null, null, cancellationToken))?.Body;
        }
        return content is null ? ResponseBuilder.Error($"Agent '{subject}' not found.", ErrorCodes.NotFound)
            : Loaded(source, content);

        LegacyPersonaMember? SelectBody(LegacyPersonaMember[] candidates)
        {
            if (candidates.Length > 1) candidates = candidates.Where(member => member.Address.Value == path).ToArray();
            return candidates.Length == 1 ? candidates[0] : null;
        }

        McpResponse Loaded(LegacyPersonaMember member, string text)
        {
            Budget.RecordAccess(member.Address.Value, text.Length);
            string? toolContent = fullResource ? null : text;
            var response = matches.Length > 1
                ? ResponseBuilder.SuccessWithWarning(toolContent).WithInfo(LegacyPersonaInventory.Retired, LegacyPersonaInventory.Overlap)
                : ResponseBuilder.Success(toolContent).WithInfo(LegacyPersonaInventory.Retired);
            if (fullResource) response = response with { Content = text };
            return response.WithPath(member.Address.Value).WithAction("loaded");
        }
    }

    internal McpResponse ListAgents(CancellationToken cancellationToken)
    {
        var store = CurrentStore;
        using WorkspaceLease lease = EnterFileEntityAdmission(store, mutation: false, cancellationToken);
        var groups = LegacyPersonaInventory.Enumerate(store, lease, cancellationToken)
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

    private static McpResponse? RecoverAbsentPersona(IMemoryStore store, WorkspaceLease lease, string subject, CancellationToken ct)
    {
        if (lease.CapturedAbsentWorkspace) return null;
        using var scopes = LegacyPersonaInventory.HoldNmpRecoveryBarrier(store, lease, includeCurrent: true, ct);
        string directory = PathRouter.ToFileEntityDir("agent", store.WorkspaceRoot);
        if (!Directory.Exists(directory)) return null;
        string lockPath = Path.Combine(directory, ".lock");
        if (!PathContainment.IsWithin(directory, lockPath)) throw new ScopeContainmentException("agent");
        using var entityLock = FileLock.AcquireExclusive(lockPath, TimeSpan.FromSeconds(5), ct);
        var coordinator = new FileEntityTransactionCoordinator(store.WorkspaceRoot);
        // Recheck under the entity lock. A case-distinct peer can appear between the first
        // inventory and acquisition. Ambiguous names permit inspection only.
        var markdown = LegacyPersonaInventory.Enumerate(store, lease, ct).Where(member => member.IsMarkdown &&
            member.Address.Value.Equals("/agent/" + subject, StringComparison.OrdinalIgnoreCase));
        var pending = markdown.Skip(1).Any() ? coordinator.InspectPendingEvidenceUnderLock(directory, "agent", subject, ct)
            : coordinator.RecoverPendingEvidence(directory, "agent", subject, ct);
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
        LegacyPersonaMember[] FindMatches() => LegacyPersonaInventory.Enumerate(store, lease, cancellationToken)
            .Where(member => member.Address.Value.Equals("/agent/" + subject, StringComparison.OrdinalIgnoreCase)).ToArray();
        var matches = FindMatches();
        if (matches.Length == 0)
        {
            if (RecoverAbsentPersona(store, lease, subject, cancellationToken) is { } failure) return failure;
            matches = FindMatches();
        }
        if (matches.Length > 1) return PersonaConflict();
        if (matches.Length == 0)
            return ResponseBuilder.Error($"Agent '{subject}' not found.", ErrorCodes.NotFound);
        var member = matches[0];
        if (!member.IsHistorical)
            LegacyPersonaInventory.VerifyNmpRecoveryBeforeDeletion(store, lease, includeCurrent: member.IsMarkdown, cancellationToken);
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
