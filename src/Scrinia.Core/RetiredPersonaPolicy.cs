using Scrinia.Core.Models;

namespace Scrinia.Core;

internal static class RetiredPersonaPolicy
{
    internal const string ErrorCode = "RESERVED_PATH_OPERATION_FORBIDDEN";
    internal const string Message = "Stored-agent authoring is retired. Put assistant instructions in your harness configuration, reusable procedures in /skill/, and facts in ordinary memory paths.";

    internal static bool IsPersona(MemoryAddress address) => address.IsValid &&
        address.Kind == MemoryAddressKind.Persistent && (address.Value.Equals("/agent", StringComparison.OrdinalIgnoreCase) ||
            LegacyPersonaInventory.IsPersona(address.Value));

    // A forbidden link still validates and inspects both file entities before returning its policy error.
    internal static (string Kind, string Name)[] FileEndpoints(MemoryAddress address, MemoryAddress? destination)
    {
        MemoryAddress[] endpoints = destination is { } target ? [address, target] : [address];
        return endpoints.Where(endpoint => IsPersona(endpoint) || endpoint.Kind == MemoryAddressKind.Persistent &&
                endpoint.Value.StartsWith("/skill/", StringComparison.OrdinalIgnoreCase))
            .Select(endpoint => (IsPersona(endpoint) ? "agent" : "skill",
                endpoint.Value.Split('/', 3).ElementAtOrDefault(2) ?? ""))
            .ToArray();
    }

    internal static bool ForbidsAuthoring(string operation, MemoryAddress address, MemoryAddress? destination = null) =>
        operation switch
        {
            "remember" or "store" or "append" or "replace" => IsPersona(address),
            "link" => IsPersona(address) || destination is { } target && IsPersona(target),
            _ => false
        };
}
