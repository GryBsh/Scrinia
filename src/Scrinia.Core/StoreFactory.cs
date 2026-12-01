using Scrinia.Core.Search;

namespace Scrinia.Core;

/// <summary>
/// Constructs the workspace runtime store with its terminal background group.
/// The compatibility overload uses the reusable legacy group.
/// The <c>IMultiMemoryParticipantAdapterFactory</c> overload matches the historical
/// constructor pairing in <see cref="FileMemoryStore"/>.
/// </summary>
internal static class StoreFactory
{
    internal static IMemoryStore Create(
        string storeRoot,
        RankerOptions rankerOptions,
        IMultiMemoryParticipantAdapterFactory? participantAdapterFactory = null)
        => Create(storeRoot, rankerOptions, participantAdapterFactory, BackgroundWork.LegacyGroup);

    internal static IMemoryStore Create(
        string storeRoot,
        RankerOptions rankerOptions,
        IMultiMemoryParticipantAdapterFactory? participantAdapterFactory,
        BackgroundWorkGroup backgroundWork)
        => new FileMemoryStore(storeRoot, rankerOptions, null, participantAdapterFactory, backgroundWork);
}
