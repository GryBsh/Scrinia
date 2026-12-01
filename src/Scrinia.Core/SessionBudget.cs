using System.Collections.Concurrent;

namespace Scrinia.Core;

/// <summary>Compatibility access to the session budget for callers using ambient workspace contexts.</summary>
internal static class SessionBudget
{
    private static readonly SessionBudgetState Global = new();
    private static readonly AsyncLocal<SessionBudgetState?> Override = new();

    internal static SessionBudgetState Current => Override.Value ?? Global;

    public static void RecordAccess(string memoryName, long charsLoaded) => Current.RecordAccess(memoryName, charsLoaded);
    public static long TotalCharsLoaded => Current.TotalCharsLoaded;
    public static int EstimatedTokensLoaded => Current.EstimatedTokensLoaded;
    public static IReadOnlyDictionary<string, (long Chars, int EstTokens)> Breakdown => Current.Breakdown;

    internal static void OverrideStore(ConcurrentDictionary<string, long>? store) =>
        Override.Value = store is null ? null : new SessionBudgetState(store);
}
