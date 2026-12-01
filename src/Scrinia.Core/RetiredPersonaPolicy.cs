using Scrinia.Core.Models;

namespace Scrinia.Core;

internal static class RetiredPersonaPolicy
{
    internal const string ErrorCode = "RESERVED_PATH_OPERATION_FORBIDDEN";
    internal const string Message = "Stored-agent authoring is retired. Put assistant instructions in your harness configuration, reusable procedures in /skill/, and facts in ordinary memory paths.";

    // Scope creation sanitizes each segment. Classify every public operation by the same identity.
    internal static bool TargetsPersonaStorage(MemoryAddress address)
    {
        if (!address.IsValid || address.Kind != MemoryAddressKind.Persistent) return false;
        int slash = address.Value.IndexOf('/', 1);
        return MemoryNaming.NameEquals(slash < 0 ? address.Value[1..] : address.Value[1..slash], "agent");
    }

    internal static MemoryAddress CanonicalPersona(MemoryAddress address)
    {
        if (!TargetsPersonaStorage(address)) return address;
        int slash = address.Value.IndexOf('/', 1);
        return MemoryAddress.Parse(slash < 0 ? "/agent" : "/agent" + address.Value[slash..]);
    }

    private static string? FileKind(MemoryAddress endpoint) => TargetsPersonaStorage(endpoint) ? "agent" :
        endpoint.Kind == MemoryAddressKind.Persistent && endpoint.Value.StartsWith("/skill/", StringComparison.OrdinalIgnoreCase)
            ? "skill" : null;

    internal static (string Kind, string Name)[] FileEndpoints(MemoryAddress address, MemoryAddress? destination)
    {
        MemoryAddress[] endpoints = destination is { } target ? [address, target] : [address];
        var entities = new List<(string Kind, string Name)>();
        foreach (MemoryAddress endpoint in endpoints)
        {
            if (FileKind(endpoint) is { } kind)
                entities.Add((kind, endpoint.Value.Split('/', 3).ElementAtOrDefault(2) ?? ""));
        }
        return entities.ToArray();
    }

    internal static void VerifyOrdinaryLinkPeer(IMemoryStore store, WorkspaceLease lease, MemoryAddress address,
        MemoryAddress? destination, CancellationToken ct)
    {
        if (destination is not { } target) return;
        // Called only for forbidden authoring: at least one endpoint belongs to the persona namespace.
        MemoryAddress peer = TargetsPersonaStorage(address) ? target : address;
        if (peer.Kind == MemoryAddressKind.Ephemeral || FileKind(peer) is not null) return;
        ScopeRecoveryInspection.VerifyExistingScope(store, lease, store.ResolveAddress(peer).Scope, ct);
    }

    internal static bool ForbidsAuthoring(string operation, MemoryAddress address, MemoryAddress? destination = null) =>
        operation switch
        {
            "remember" or "store" or "append" or "replace" or "compact" => TargetsPersonaStorage(address),
            "link" => TargetsPersonaStorage(address) || destination is { } target && TargetsPersonaStorage(target),
            _ => false
        };
}
