using System.IO;
using Scrinia.Core;
using Xunit;

namespace Scrinia.Tests;

public class PersistenceFaultInjectorTests
{
    [Fact]
    public async Task OnceFault_InChildFlowPreservesContextLocalParentSchedule()
    {
        const PersistenceFaultInjector.FaultPhase phase = PersistenceFaultInjector.FaultPhase.AppendJournalWrite;
        PersistenceFaultInjector.FailOnceAt(phase, "append");
        Exception? childFault = await Task.Run(() => PersistenceFaultInjector.ThrowIfInjectedOrNull(phase, "append"));

        Assert.IsType<IOException>(childFault);
        Assert.IsType<IOException>(PersistenceFaultInjector.ThrowIfInjectedOrNull(phase, "append"));
        Assert.Null(PersistenceFaultInjector.ThrowIfInjectedOrNull(phase, "append"));
    }

    [Fact]
    public async Task FileEntityOnceFault_IsConsumedAcrossChildFlow()
    {
        const PersistenceFaultInjector.FaultPhase phase = PersistenceFaultInjector.FaultPhase.FileEntityBodyWrite;
        PersistenceFaultInjector.FailOnceAt(phase, "entity");
        Exception? childFault = await Task.Run(() => PersistenceFaultInjector.ThrowIfInjectedOrNull(phase, "entity"));

        Assert.IsType<IOException>(childFault);
        Assert.Null(PersistenceFaultInjector.ThrowIfInjectedOrNull(phase, "entity"));
    }

    [Fact]
    public async Task ParallelFaultScopes_DoNotClearEachOther()
    {
        const PersistenceFaultInjector.FaultPhase phase = PersistenceFaultInjector.FaultPhase.FileEntityBodyWrite;
        PersistenceFaultInjector.FailOnceAt(phase, "shared");
        var cleared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task clearing = Task.Run(async () =>
        {
            await ready.Task;
            PersistenceFaultInjector.ClearFaults();
            cleared.SetResult();
            Assert.Null(PersistenceFaultInjector.ThrowIfInjectedOrNull(phase, "shared"));
        });
        Task observing = Task.Run(async () =>
        {
            ready.SetResult();
            await cleared.Task;
            Assert.IsType<IOException>(PersistenceFaultInjector.ThrowIfInjectedOrNull(phase, "shared"));
        });

        await Task.WhenAll(clearing, observing);
    }

    [Fact]
    public void ThrowOnceAt_ThrowsOnceThenClears()
    {
        PersistenceFaultInjector.ClearFaults();
        try
        {
            PersistenceFaultInjector.Inject = (phase, tag) => new IOException($"boom {phase} {tag}");
            PersistenceFaultInjector.FailOnceAt(PersistenceFaultInjector.FaultPhase.AppendJournalWrite, "op-1");

            var first = Assert.Throws<IOException>(
                () => PersistenceFaultInjector.ThrowIfInjected(PersistenceFaultInjector.FaultPhase.AppendJournalWrite, "op-1"));
            Assert.Contains("boom", first.Message);

            // Once-only: the second call at the same (phase, tag) must not throw again.
            Assert.Null(PersistenceFaultInjector.ThrowIfInjectedOrNull(PersistenceFaultInjector.FaultPhase.AppendJournalWrite, "op-1"));
        }
        finally { PersistenceFaultInjector.ClearFaults(); PersistenceFaultInjector.Inject = null; }
    }

    [Fact]
    public void FailPersistentlyAt_ThrowsEveryTime()
    {
        PersistenceFaultInjector.ClearFaults();
        try
        {
            PersistenceFaultInjector.Inject = (_phase, _tag) => new TimeoutException("held");
            PersistenceFaultInjector.FailPersistentlyAt(PersistenceFaultInjector.FaultPhase.MultiCommittedPublished, "tx-9");
            Assert.Throws<TimeoutException>(
                () => PersistenceFaultInjector.ThrowIfInjected(PersistenceFaultInjector.FaultPhase.MultiCommittedPublished, "tx-9"));
            Assert.Throws<TimeoutException>(
                () => PersistenceFaultInjector.ThrowIfInjected(PersistenceFaultInjector.FaultPhase.MultiCommittedPublished, "tx-9"));
        }
        finally { PersistenceFaultInjector.ClearFaults(); PersistenceFaultInjector.Inject = null; }
    }

    [Fact]
    public void ClearFaults_ResetsAllScheduledSeams()
    {
        PersistenceFaultInjector.Inject = (_phase, _tag) => new IOException("x");
        PersistenceFaultInjector.FailPersistentlyAt(PersistenceFaultInjector.FaultPhase.WholeEvidenceWrite, "a");
        PersistenceFaultInjector.ClearFaults();
        Assert.Null(PersistenceFaultInjector.ThrowIfInjectedOrNull(PersistenceFaultInjector.FaultPhase.WholeEvidenceWrite, "a"));
    }

    [Fact]
    public void FaultPhase_CoversEverySourceEnumMember()
    {
        // DurableWritePhase(4) + AppendFaultPoint(21) + WholeMemoryFaultPoint(12) +
        // RestoreJournalTransition(9) + MultiMemoryTransactionTransition(4) + FileEntityFaultPoint(10)
        // = 60. (DurableWritePhase gained the BeforeDirSync phase in the P1 dir-sync fix; the real
        // source enums have 21 append members and 60 total — verified against the six enums below.)
        Assert.Equal(60, Enum.GetValues<PersistenceFaultInjector.FaultPhase>().Length);
        Assert.Equal(4, Enum.GetNames<DurableWritePhase>().Length);
        Assert.Equal(21, Enum.GetNames<AppendFaultPoint>().Length);
        Assert.Equal(12, Enum.GetNames<WholeMemoryFaultPoint>().Length);
        Assert.Equal(9, Enum.GetNames<RestoreJournalTransition>().Length);
        Assert.Equal(4, Enum.GetNames<MultiMemoryTransactionTransition>().Length);
        Assert.Equal(10, Enum.GetNames<FileEntityFaultPoint>().Length);
    }
}
