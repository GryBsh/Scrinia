using System.Net;
using System.Net.Http.Headers;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Scrinia.Core.Resilience;

namespace Scrinia.Tests;

public sealed class ResilienceTimingTests
{
    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Cooldown_FromTimestampZero_AdmitsOneTrialAtDeadline()
    {
        var clock = new ResilienceTestClock();
        var breaker = new CircuitBreaker(new(Threshold: 1, CooldownSeconds: 1), clock);
        Assert.Equal(0L, clock.GetTimestamp());
        breaker.RecordFailure();

        Assert.Equal(CircuitState.Open, breaker.State);
        clock.Advance(TimeSpan.FromMilliseconds(999));
        Assert.Equal(CircuitState.Open, breaker.State);
        Assert.Null(breaker.TryEnterHalfOpen());
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(CircuitState.HalfOpen, breaker.State);

        var contenders = Enumerable.Range(0, 8).Select(_ => Task.Run(breaker.TryEnterHalfOpen));
        var trials = await Task.WhenAll(contenders).WaitAsync(Watchdog);
        using var winner = Assert.Single(trials, trial => trial is not null);
        Assert.Null(breaker.TryEnterHalfOpen());
    }

    [Fact]
    public void SuccessKeepsHeldTrialAndResetAllowsANewOwner()
    {
        var clock = new ResilienceTestClock();
        var breaker = new CircuitBreaker(new(Threshold: 1, CooldownSeconds: 1), clock);
        breaker.RecordFailure();
        clock.Advance(TimeSpan.FromSeconds(1));
        using var original = breaker.TryEnterHalfOpen();
        Assert.NotNull(original);

        breaker.RecordSuccess();
        breaker.RecordFailure();
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(breaker.TryEnterHalfOpen());

        breaker.Reset();
        breaker.RecordFailure();
        clock.Advance(TimeSpan.FromSeconds(1));
        using var replacement = breaker.TryEnterHalfOpen();
        Assert.NotNull(replacement);
        original.Dispose();
        Assert.Null(breaker.TryEnterHalfOpen());
    }

    [Fact]
    public void Cooldown_IgnoresIndependentUtcJumps()
    {
        var clock = new ResilienceTestClock();
        var breaker = new CircuitBreaker(new(Threshold: 1, CooldownSeconds: 1), clock);
        breaker.RecordFailure();
        clock.UtcOffset = TimeSpan.FromDays(7);
        Assert.Equal(CircuitState.Open, breaker.State);
        clock.UtcOffset = TimeSpan.FromDays(-7);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(CircuitState.HalfOpen, breaker.State);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task RetryBudget_InvokesInitialAttemptPlusRetries(int retries)
    {
        int calls = 0;
        var clock = new ResilienceTestClock();
        var pending = RetryPolicy.ExecuteAsync(() => Task.FromResult(++calls), _ => true,
            new(retries, BaseDelayMs: 1), null, default, clock);

        for (int attempt = 0; attempt < retries; attempt++)
        {
            var due = await clock.NextDelayAsync();
            Assert.Equal(TimeSpan.FromMilliseconds(1 << attempt), due);
            clock.Advance(due);
        }

        Assert.Equal(1 + retries, await pending.WaitAsync(Watchdog));
        Assert.Equal(1 + retries, calls);
    }

    [Theory]
    [InlineData(false, 10)]
    [InlineData(true, 10)]
    [InlineData(false, 301)]
    public async Task RetryAfter_WaitsUntilServerDeadline(bool httpDate, int seconds)
    {
        int calls = 0;
        var clock = new ResilienceTestClock();
        var deadline = clock.GetUtcNow().AddSeconds(seconds + 60);
        clock.UtcOffset = TimeSpan.FromMinutes(1);
        var wait = TimeSpan.FromSeconds(seconds);
        var pending = RetryPolicy.ExecuteAsync(() =>
        {
            if (Interlocked.Increment(ref calls) > 1)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));

            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = httpDate
                ? new RetryConditionHeaderValue(deadline)
                : new RetryConditionHeaderValue(wait);
            return Task.FromResult(response);
        }, TransientDetector.IsTransient, new(1, 1), null, default, clock);

        Assert.Equal(wait, await clock.NextDelayAsync());
        var millisecond = TimeSpan.FromMilliseconds(1);
        clock.Advance(wait - millisecond);
        Assert.Equal(1, Volatile.Read(ref calls));
        clock.Advance(millisecond);
        using var result = await pending.WaitAsync(Watchdog);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task CancellationDuringDelay_PropagatesWithoutAnotherAttempt()
    {
        int calls = 0;
        using var cancellation = new CancellationTokenSource();
        var clock = new ResilienceTestClock();
        var pending = RetryPolicy.ExecuteAsync(() =>
        {
            calls++;
            return Task.FromException<int>(new TimeoutException());
        }, _ => false, new(2, 1), null, cancellation.Token, clock);

        Assert.Equal(TimeSpan.FromMilliseconds(1), await clock.NextDelayAsync());
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(Watchdog));
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task SyncZeroRetries_ReturnsOnFirstAttemptWithoutClockAdvance()
    {
        int calls = 0;
        var clock = new ResilienceTestClock();
        var pending = Task.Run(() => RetryPolicy.Execute(() => ++calls, _ => true, new(0), null, clock));
        Assert.Equal(1, await pending.WaitAsync(Watchdog));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SyncRetry_WaitsOnProvidedClock(bool throwException)
    {
        int calls = 0;
        var clock = new ResilienceTestClock();
        var pending = Task.Run(() => RetryPolicy.Execute(() =>
        {
            if (Interlocked.Increment(ref calls) == 1 && throwException)
                throw new TimeoutException();
            return calls;
        }, value => value == 1, new(1, 1), null, clock));

        Assert.Equal(TimeSpan.FromMilliseconds(1), await clock.NextDelayAsync());
        Assert.Equal(1, Volatile.Read(ref calls));
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(2, await pending.WaitAsync(Watchdog));
    }

    [Fact]
    public async Task SystemClockOverloads_PreserveClrSignaturesAndOptionalCallSites()
    {
        Assert.NotNull(typeof(CircuitBreaker).GetConstructor([typeof(CircuitBreakerOptions)]));
        AssertLegacyRetrySignature(nameof(RetryPolicy.Execute), typeof(int), typeof(Func<int>),
            typeof(Func<int, bool>), typeof(RetryOptions), typeof(ILogger));
        AssertLegacyRetrySignature(nameof(RetryPolicy.ExecuteAsync), typeof(Task<int>), typeof(Func<Task<int>>),
            typeof(Func<int, bool>), typeof(RetryOptions), typeof(ILogger), typeof(CancellationToken));
        Assert.Equal(CircuitState.Closed, new CircuitBreaker(options: null).State);
        Assert.Equal(42, RetryPolicy.Execute(() => 42, _ => false, logger: null));
        Assert.Equal(42, await RetryPolicy.ExecuteAsync(() => Task.FromResult(42), _ => false, ct: default));
    }

    private static void AssertLegacyRetrySignature(string name, Type returnType, params Type[] parameterTypes)
    {
        var methods = typeof(RetryPolicy).GetMethods()
            .Where(method => method.Name == name && method.IsGenericMethodDefinition)
            .Select(method => method.MakeGenericMethod(typeof(int)));
        var match = Assert.Single(methods, method => method.GetParameters()
            .Select(parameter => parameter.ParameterType).SequenceEqual(parameterTypes));
        Assert.Equal(returnType, match.ReturnType);
    }
}

// Registrations are published after the fake timer exists, so the driver can safely advance it.
internal sealed class ResilienceTestClock : TimeProvider
{
    private static readonly DateTimeOffset Origin = DateTimeOffset.UnixEpoch;
    private readonly FakeTimeProvider _timers = new(Origin);
    private readonly Channel<TimeSpan> _registrations = Channel.CreateUnbounded<TimeSpan>();

    public TimeSpan UtcOffset { get; set; }
    public override DateTimeOffset GetUtcNow() => _timers.GetUtcNow() + UtcOffset;
    public override long GetTimestamp() => (_timers.GetUtcNow() - Origin).Ticks;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public void Advance(TimeSpan duration) => _timers.Advance(duration);

    public Task<TimeSpan> NextDelayAsync() =>
        _registrations.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = _timers.CreateTimer(callback, state, dueTime, period);
        _registrations.Writer.TryWrite(dueTime);
        return timer;
    }
}
