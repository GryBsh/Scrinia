using FluentAssertions;
using Scrinia.Core;
using Xunit;

namespace Scrinia.Tests;

public sealed class DurableWritePhaseMappingTests
{
    [Theory]
    [MemberData(nameof(AllPhasePairs))]
    public void MapDurableWritePhase_RoundTripsEveryPhase(
        object phase, object expected) =>
        PersistenceFaultInjector.MapDurableWritePhase((DurableWritePhase)phase)
            .Should().Be((PersistenceFaultInjector.FaultPhase)expected);

    public static IEnumerable<object[]> AllPhasePairs() =>
    [
        new object[] { DurableWritePhase.BeforeWrite, PersistenceFaultInjector.FaultPhase.BeforeWrite },
        new object[] { DurableWritePhase.BeforeFlush, PersistenceFaultInjector.FaultPhase.BeforeFlush },
        new object[] { DurableWritePhase.BeforeMove, PersistenceFaultInjector.FaultPhase.BeforeMove },
        new object[] { DurableWritePhase.BeforeDirSync, PersistenceFaultInjector.FaultPhase.BeforeDirSync },
    ];
}
