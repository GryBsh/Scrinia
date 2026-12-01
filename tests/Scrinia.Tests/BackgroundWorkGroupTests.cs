using Scrinia.Core;
using Scrinia.Core.Models;
using Scrinia.Core.Search;

namespace Scrinia.Tests;

public sealed class BackgroundWorkGroupTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(5);
    private static TaskCompletionSource Barrier() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Fact]
    public async Task TwoGroups_DrainDoesNotTouchOtherGroup()
    {
        var first = new BackgroundWorkGroup();
        var other = new BackgroundWorkGroup();
        var token = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = Barrier();
        other.Fire(async ct =>
        {
            token.SetResult(ct);
            await release.Task;
        }, "foreign work");
        var foreignToken = await token.Task.WaitAsync(Deadline);
        try
        {
            Assert.True(await first.DrainAsync(TimeSpan.Zero).WaitAsync(Deadline));
            var firstStarted = Barrier();
            first.Fire(async ct =>
            {
                firstStarted.SetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }, "cancel this group");
            await firstStarted.Task.WaitAsync(Deadline);
            var local = await first.CompleteAsync(TimeSpan.Zero, TimeSpan.Zero);
            Assert.False(local.Completed);
            await local.Completion.WaitAsync(Deadline);
            Assert.False(foreignToken.IsCancellationRequested);
            Assert.Equal(1, other.InFlightCount);
        }
        finally
        {
            release.TrySetResult();
            await other.CompleteAsync(Deadline, TimeSpan.Zero);
        }
    }

    [Fact]
    public async Task LaterTerminalCancellation_AccountsForCallbacksAndIgnoresNonterminalGroups()
    {
        var group = new BackgroundWorkGroup();
        var ready = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var callbackStarted = Barrier();
        var workerExit = Barrier();
        using var release = new ManualResetEventSlim();
        group.Fire(async ct =>
        {
            ready.SetResult(ct);
            await workerExit.Task;
        }, "wait for terminal cancellation");
        var token = await ready.Task.WaitAsync(Deadline);
        using var registration = token.Register(() =>
        {
            callbackStarted.SetResult();
            release.Wait(Deadline);
        });
        group.RequestTerminalCancellation();
        Assert.False(token.IsCancellationRequested);
        var terminal = group.CompleteAsync(Timeout.InfiniteTimeSpan, TimeSpan.Zero);
        try
        {
            group.RequestTerminalCancellation();
            group.RequestTerminalCancellation();
            await callbackStarted.Task.WaitAsync(Deadline);
            workerExit.TrySetResult();
            Assert.True(SpinWait.SpinUntil(() => group.InFlightCount == 0, Deadline));
            Assert.False(terminal.IsCompleted);
        }
        finally
        {
            workerExit.TrySetResult();
            release.Set();
        }
        var result = await terminal.WaitAsync(Deadline);
        Assert.False(result.Completed);
        await result.Completion.WaitAsync(Deadline);
        group.RequestTerminalCancellation();
    }

    [Fact]
    public async Task TerminalTimeout_RetainsWorkAndEventuallyCompletes()
    {
        var group = new BackgroundWorkGroup();
        var release = Barrier();
        var captured = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tokenUsable = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        group.Fire(async ct =>
        {
            captured.SetResult(ct);
            await release.Task;
            tokenUsable.SetResult(ct.WaitHandle.WaitOne(0));
        }, "retained work");
        var token = await captured.Task.WaitAsync(Deadline);
        try
        {
            var result = await group.CompleteAsync(TimeSpan.Zero, TimeSpan.Zero).WaitAsync(Deadline);
            Assert.False(result.Completed);
            Assert.False(result.Completion.IsCompleted);
            Assert.Equal(1, group.InFlightCount);
            Assert.Throws<ObjectDisposedException>(() => group.Fire(_ => Task.CompletedTask, "external work"));
            Assert.Throws<ObjectDisposedException>(() => group.Register(new Participant(_ => Task.CompletedTask)));
            release.SetResult();
            Assert.True(await tokenUsable.Task.WaitAsync(Deadline));
            await result.Completion.WaitAsync(Deadline);
            Assert.Equal(0, group.InFlightCount);
            Assert.Throws<ObjectDisposedException>(() => { _ = token.WaitHandle; });
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task TerminalCompletion_RejectsLaterAdmission()
    {
        var group = new BackgroundWorkGroup();
        var result = await group.CompleteAsync(Deadline, TimeSpan.Zero).WaitAsync(Deadline);
        Assert.True(result.Completed);
        Assert.True(result.Completion.IsCompletedSuccessfully);
        Assert.Throws<ObjectDisposedException>(() => group.Fire(_ => Task.CompletedTask, "late work"));
        Assert.Throws<ObjectDisposedException>(() => group.Register(new Participant(_ => Task.CompletedTask)));
    }

    [Fact]
    public async Task TerminalDrain_IncludesWorkQueuedByAdmittedWork()
    {
        var group = new BackgroundWorkGroup();
        var parentStarted = Barrier();
        var queueChild = Barrier();
        var childStarted = Barrier();
        var finishChild = Barrier();
        group.Fire(async _ =>
        {
            parentStarted.SetResult();
            await queueChild.Task;
            group.Register(new Participant(_ =>
            {
                group.Fire(async _ =>
                {
                    childStarted.SetResult();
                    await finishChild.Task;
                }, "participant child");
                return Task.CompletedTask;
            }));
        }, "parent");
        try
        {
            await parentStarted.Task.WaitAsync(Deadline);
            var terminal = group.CompleteAsync(Deadline, TimeSpan.Zero);
            queueChild.SetResult();
            await childStarted.Task.WaitAsync(Deadline);
            Assert.False(terminal.IsCompleted);
            finishChild.SetResult();
            Assert.True((await terminal.WaitAsync(Deadline)).Completed);
        }
        finally
        {
            queueChild.TrySetResult();
            finishChild.TrySetResult();
        }
    }

    [Fact]
    public async Task TerminalDrain_IncludesDeferredAdmissionsFromReusableDrain()
    {
        var group = new BackgroundWorkGroup();
        var publishing = Barrier();
        var replay = Barrier();
        var workStarted = Barrier();
        var finishWork = Barrier();
        var participantFlushed = Barrier();
        group.BeforeDeferredWorkReleaseForTests = _ =>
        {
            publishing.SetResult();
            replay.Task.GetAwaiter().GetResult();
        };
        try
        {
            Assert.True(await group.DrainAsync(Deadline).WaitAsync(Deadline));
            await publishing.Task.WaitAsync(Deadline);
            using var registration = group.Register(new Participant(_ =>
            {
                participantFlushed.SetResult();
                return Task.CompletedTask;
            }));
            group.Fire(async _ =>
            {
                workStarted.SetResult();
                await finishWork.Task;
            }, "deferred work");

            var result = await group.CompleteAsync(TimeSpan.Zero, TimeSpan.Zero).WaitAsync(Deadline);
            Assert.False(result.Completed);
            Assert.False(result.Completion.IsCompleted);
            replay.SetResult();
            await Task.WhenAll(workStarted.Task, participantFlushed.Task).WaitAsync(Deadline);
            Assert.False(result.Completion.IsCompleted);
            finishWork.SetResult();
            await result.Completion.WaitAsync(Deadline);
        }
        finally
        {
            replay.TrySetResult();
            finishWork.TrySetResult();
        }
    }

    [Fact]
    public async Task TerminalCompletion_WaitsForCancellationCallbacksAfterWorkReturns()
    {
        var group = new BackgroundWorkGroup();
        var registered = Barrier();
        var cancellationStarted = Barrier();
        var finishCallback = Barrier();
        group.Fire(async ct =>
        {
            ct.Register(() =>
            {
                cancellationStarted.SetResult();
                finishCallback.Task.GetAwaiter().GetResult();
            });
            registered.SetResult();
            await cancellationStarted.Task;
        }, "cancellation callback");
        try
        {
            await registered.Task.WaitAsync(Deadline);
            var result = await group.CompleteAsync(TimeSpan.Zero, TimeSpan.Zero).WaitAsync(Deadline);
            await cancellationStarted.Task.WaitAsync(Deadline);
            Assert.False(result.Completed);
            Assert.False(result.Completion.IsCompleted);
            finishCallback.SetResult();
            await result.Completion.WaitAsync(Deadline);
        }
        finally
        {
            finishCallback.TrySetResult();
        }
    }

    [Fact]
    public async Task TerminalCancellation_SettlesParticipantThatRetainsPendingData()
    {
        var group = new BackgroundWorkGroup();
        var firstStarted = Barrier();
        var release = Barrier();
        var retried = Barrier();
        int attempts = 0;
        var participant = new Participant(async ct =>
        {
            if (Interlocked.Increment(ref attempts) > 1)
                retried.TrySetResult();

            firstStarted.TrySetResult();
            await release.Task;
            ct.ThrowIfCancellationRequested();
        }, hasPendingWork: () => true);
        using var registration = group.Register(participant);
        try
        {
            var result = await group.CompleteAsync(TimeSpan.Zero, TimeSpan.Zero).WaitAsync(Deadline);
            await firstStarted.Task.WaitAsync(Deadline);
            Assert.False(result.Completed);
            Assert.False(result.Completion.IsCompleted);
            release.SetResult();

            Task settled = await Task.WhenAny(result.Completion, retried.Task).WaitAsync(Deadline);
            Assert.Same(result.Completion, settled);
            await result.Completion;
            Assert.True(participant.HasPendingWork);
            Assert.Equal(1, Volatile.Read(ref attempts));
            Assert.Equal(0, group.InFlightCount);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task TerminalCancellation_FlushesNewWorkQueuedAfterParticipantReturnsClean()
    {
        var group = new BackgroundWorkGroup();
        var workerStarted = Barrier();
        var queueNewWork = Barrier();
        var firstFlushed = Barrier();
        var secondFlushed = Barrier();
        int pending = 1;
        int attempts = 0;
        using var registration = group.Register(new Participant(_ =>
        {
            Volatile.Write(ref pending, 0);
            if (Interlocked.Increment(ref attempts) == 1)
                firstFlushed.SetResult();
            else
                secondFlushed.TrySetResult();
            return Task.CompletedTask;
        }, () => Volatile.Read(ref pending) != 0));
        group.Fire(async _ =>
        {
            workerStarted.SetResult();
            await queueNewWork.Task;
            Volatile.Write(ref pending, 1);
            await secondFlushed.Task;
        }, "queue and await a fresh participant flush");

        try
        {
            await workerStarted.Task.WaitAsync(Deadline);
            var result = await group.CompleteAsync(TimeSpan.Zero, TimeSpan.Zero).WaitAsync(Deadline);
            Assert.False(result.Completed);
            await firstFlushed.Task.WaitAsync(Deadline);
            using var deadline = new CancellationTokenSource(Deadline);
            while (group.InFlightCount != 1)
                await Task.Delay(1, deadline.Token);
            Assert.False(result.Completion.IsCompleted);
            queueNewWork.SetResult();

            await result.Completion.WaitAsync(Deadline);
            Assert.Equal(2, Volatile.Read(ref attempts));
            Assert.Equal(0, Volatile.Read(ref pending));
        }
        finally
        {
            queueNewWork.TrySetResult();
            secondFlushed.TrySetResult();
        }
    }

    [Fact]
    public async Task TerminalCancellation_ReportsThrowingCallbackAndSettlesWorkersWithinGrace()
    {
        var group = new BackgroundWorkGroup();
        var captured = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var workerStarted = Barrier();
        var workerExited = Barrier();
        const string sentinel = "terminal cancellation callback sentinel";
        group.Fire(ct =>
        {
            ct.Register(() => throw new InvalidOperationException(sentinel));
            captured.SetResult(ct);
            return Task.CompletedTask;
        }, "register throwing callback");
        group.Fire(async ct =>
        {
            workerStarted.SetResult();
            try { await Task.Delay(Timeout.Infinite, ct); }
            finally { workerExited.SetResult(); }
        }, "cooperative worker");

        var token = await captured.Task.WaitAsync(Deadline);
        await workerStarted.Task.WaitAsync(Deadline);
        var previous = Console.Error;
        using var capturedErrors = new StringWriter();
        Console.SetError(capturedErrors);
        try
        {
            var result = await group.CompleteAsync(TimeSpan.Zero, Deadline).WaitAsync(Deadline);
            Assert.False(result.Completed);
            Assert.True(result.Completion.IsCompletedSuccessfully);
            Assert.True(workerExited.Task.IsCompletedSuccessfully);
            Assert.Throws<ObjectDisposedException>(() => { _ = token.WaitHandle; });
            Assert.Contains(sentinel, capturedErrors.ToString());
        }
        finally
        {
            Console.SetError(previous);
        }
    }

    [Fact]
    public async Task TerminalCancellation_TriggeredByOverlappingDrainReportsIncomplete()
    {
        var group = new BackgroundWorkGroup();
        var workerStarted = Barrier();
        var reusableAdmitted = Barrier();
        var releaseReusable = Barrier();
        group.Fire(async ct =>
        {
            workerStarted.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
        }, "shared shutdown generation");
        await workerStarted.Task.WaitAsync(Deadline);
        group.DrainGateWaitObservedForTests = _ =>
        {
            reusableAdmitted.SetResult();
            releaseReusable.Task.GetAwaiter().GetResult();
        };
        try
        {
            var reusable = group.DrainAsync(TimeSpan.Zero);
            await reusableAdmitted.Task.WaitAsync(Deadline);
            var terminal = group.CompleteAsync(Deadline, TimeSpan.Zero);
            releaseReusable.SetResult();

            Assert.False(await reusable.WaitAsync(Deadline));
            var result = await terminal.WaitAsync(Deadline);
            Assert.False(result.Completed);
            Assert.True(result.Completion.IsCompletedSuccessfully);
        }
        finally
        {
            releaseReusable.TrySetResult();
        }
    }

    [Fact]
    public async Task TerminalDrain_WaitsForFlushStillActiveAfterReusableTimeout()
    {
        var group = new BackgroundWorkGroup();
        var firstFlushStarted = Barrier();
        var terminalPass = Barrier();
        var release = Barrier();
        using var participant = group.Register(new Participant(async _ =>
        {
            firstFlushStarted.TrySetResult();
            await release.Task;
        }));
        try
        {
            var previous = group.DrainAsync(TimeSpan.Zero);
            await firstFlushStarted.Task.WaitAsync(Deadline);
            Assert.False(await previous.WaitAsync(Deadline));
            using var next = group.Register(new Participant(async _ =>
            {
                terminalPass.SetResult();
                await release.Task;
            }));
            var terminal = group.CompleteAsync(Deadline, TimeSpan.Zero);
            await terminalPass.Task.WaitAsync(Deadline);
            Assert.Equal(2, group.InFlightCount);
            release.SetResult();
            Assert.True((await terminal.WaitAsync(Deadline)).Completed);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task TerminalCompletion_ReleasesRetiredReusableToken()
    {
        var group = new BackgroundWorkGroup();
        var capture = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        group.Fire(async ct =>
        {
            capture.SetResult(ct);
            await Task.Delay(Timeout.Infinite, ct);
        }, "retired generation");
        var retired = await capture.Task.WaitAsync(Deadline);
        Assert.False(await group.DrainAsync(TimeSpan.Zero).WaitAsync(Deadline));
        Assert.True(retired.WaitHandle.WaitOne(0));

        Assert.True((await group.CompleteAsync(Deadline, TimeSpan.Zero)).Completed);
        Assert.Throws<ObjectDisposedException>(() => { _ = retired.WaitHandle; });
    }

    [Fact]
    public async Task StoreFactory_FactSidecarIsFlushedByItsOwner()
    {
        using var scope = new TestHelpers.StoreScope();
        var group = new BackgroundWorkGroup();
        using var store = Assert.IsType<FileMemoryStore>(
            StoreFactory.Create(scope.WorkspaceDir, RankerOptions.Default, null, group));
        store.Upsert(new ArtifactEntry("memo", "file://memo", 1, 1, DateTimeOffset.UtcNow,
            Attributes: new Dictionary<string, string[]> { ["topic"] = ["runtime"] }), "local");
        store.GetEntityFactStore();
        string sidecar = Path.Combine(store.GetStoreDirForScope("local"), "facts.json");

        Assert.True(await BackgroundWork.DrainAsync(Deadline));
        Assert.False(File.Exists(sidecar));
        Assert.True((await group.CompleteAsync(Deadline, TimeSpan.Zero)).Completed);
        Assert.True(File.Exists(sidecar));
        Assert.False(store.HasDirtyFactCache);
    }

    private sealed class Participant(Func<CancellationToken, Task> flush, Func<bool>? hasPendingWork = null) : IBackgroundWorkParticipant
    {
        public bool IsDisposed => false;
        public bool HasPendingWork => hasPendingWork?.Invoke() ?? false;
        public Task FlushAsync(CancellationToken ct) => flush(ct);
    }
}
