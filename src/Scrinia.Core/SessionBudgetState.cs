using System.Collections.Concurrent;

namespace Scrinia.Core;

/// <summary>Tracks characters retrieved by one session, with a case-insensitive per-memory breakdown.</summary>
internal sealed class SessionBudgetState
{
    private readonly ConcurrentDictionary<string, long> _store;

    internal SessionBudgetState() : this(new(StringComparer.OrdinalIgnoreCase)) { }

    internal SessionBudgetState(ConcurrentDictionary<string, long> store) => _store = store;

    internal void RecordAccess(string memoryName, long charsLoaded) =>
        _store.AddOrUpdate(memoryName, charsLoaded, (_, existing) => existing + charsLoaded);

    internal long TotalCharsLoaded
    {
        get
        {
            long total = 0;
            foreach (var entry in _store)
                total += entry.Value;
            return total;
        }
    }

    internal int EstimatedTokensLoaded => (int)(TotalCharsLoaded / 4);

    internal IReadOnlyDictionary<string, (long Chars, int EstTokens)> Breakdown
    {
        get
        {
            var result = new Dictionary<string, (long, int)>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in _store)
                result[entry.Key] = (entry.Value, (int)(entry.Value / 4));
            return result;
        }
    }
}
