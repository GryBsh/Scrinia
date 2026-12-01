using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;

namespace Scrinia.Core.Resilience;

/// <summary>Configuration for retry behavior.</summary>
public sealed record RetryOptions
{
    public int MaxRetries { get; }
    public int BaseDelayMs { get; }

    public RetryOptions(int MaxRetries = 3, int BaseDelayMs = 200)
    {
        this.MaxRetries = Math.Clamp(MaxRetries, 0, 10);
        this.BaseDelayMs = Math.Clamp(BaseDelayMs, 1, 10_000);
    }
}

/// <summary>Retry with exponential backoff and jitter.</summary>
public static class RetryPolicy
{
    /// <summary>Absolute ceiling on a single retry backoff. Caps exponential growth so an
    /// extreme configured BaseDelayMs can't produce a multi-hour wait on the last retry.</summary>
    private const long MaxDelayMs = 5L * 60 * 1000;

    /// <summary>Execute an async operation with retry on transient failures.</summary>
    public static Task<T> ExecuteAsync<T>(
        Func<Task<T>> operation,
        Func<T, bool> isTransient,
        RetryOptions? options = null,
        ILogger? logger = null,
        CancellationToken ct = default) =>
        ExecuteAsync(operation, isTransient, options, logger, ct, TimeProvider.System);

    /// <summary>Execute an async operation with retry delays measured by the supplied clock.</summary>
    [SuppressMessage("Design", "CA1068:CancellationToken parameters must come last",
        Justification = "The required clock extends the existing parameter order without changing overload resolution.")]
    public static async Task<T> ExecuteAsync<T>(
        Func<Task<T>> operation,
        Func<T, bool> isTransient,
        RetryOptions? options,
        ILogger? logger,
        CancellationToken ct,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        options ??= new RetryOptions();

        for (int attempt = 0; ; attempt++)
        {
            T result;
            try
            {
                result = await operation();
            }
            catch (Exception ex) when (attempt < options.MaxRetries && TransientDetector.IsTransient(ex))
            {
                var delay = ComputeDelay(attempt, options.BaseDelayMs);
                logger?.LogWarning(ex, "Retry {Attempt}/{Max} after {Delay}ms (exception)", attempt + 1, options.MaxRetries, delay.TotalMilliseconds);
                await Task.Delay(delay, timeProvider, ct);
                continue;
            }

            if (!isTransient(result) || attempt >= options.MaxRetries)
                return result;

            // Transient result — compute delay, check Retry-After if HttpResponseMessage
            var retryDelay = ComputeDelay(attempt, options.BaseDelayMs);
            if (result is HttpResponseMessage httpResponse)
                retryDelay = GetRetryAfterDelay(httpResponse.Headers, retryDelay, timeProvider);

            logger?.LogWarning("Retry {Attempt}/{Max} after {Delay}ms (transient response)", attempt + 1, options.MaxRetries, retryDelay.TotalMilliseconds);
            if (result is IDisposable d) d.Dispose();
            await Task.Delay(retryDelay, timeProvider, ct);
        }
    }

    /// <summary>Execute a synchronous operation with retry on transient failures.</summary>
    public static T Execute<T>(
        Func<T> operation,
        Func<T, bool> isTransient,
        RetryOptions? options = null,
        ILogger? logger = null) =>
        Execute(operation, isTransient, options, logger, TimeProvider.System);

    /// <summary>Execute a synchronous operation with retry delays measured by the supplied clock.</summary>
    public static T Execute<T>(
        Func<T> operation,
        Func<T, bool> isTransient,
        RetryOptions? options,
        ILogger? logger,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        options ??= new RetryOptions();

        for (int attempt = 0; ; attempt++)
        {
            T result;
            try
            {
                result = operation();
            }
            catch (Exception ex) when (attempt < options.MaxRetries && TransientDetector.IsTransient(ex))
            {
                var delay = ComputeDelay(attempt, options.BaseDelayMs);
                logger?.LogWarning(ex, "Retry {Attempt}/{Max} after {Delay}ms (exception)", attempt + 1, options.MaxRetries, (int)delay.TotalMilliseconds);
                Task.Delay(delay, timeProvider).GetAwaiter().GetResult();
                continue;
            }

            if (!isTransient(result) || attempt >= options.MaxRetries)
                return result;

            var retryDelay = ComputeDelay(attempt, options.BaseDelayMs);
            logger?.LogWarning("Retry {Attempt}/{Max} after {Delay}ms (transient result)", attempt + 1, options.MaxRetries, (int)retryDelay.TotalMilliseconds);
            if (result is IDisposable d) d.Dispose();
            Task.Delay(retryDelay, timeProvider).GetAwaiter().GetResult();
        }
    }

    private static TimeSpan ComputeDelay(int attempt, int baseDelayMs)
    {
        long exponential = (long)baseDelayMs * (1 << Math.Min(attempt, 10));
        int jitter = Random.Shared.Next(0, baseDelayMs);
        // Cap the total so an extreme configured BaseDelayMs can't yield a multi-hour wait.
        long cappedMs = Math.Clamp(exponential + jitter, 0, MaxDelayMs);
        return TimeSpan.FromMilliseconds(cappedMs);
    }

    private static TimeSpan GetRetryAfterDelay(HttpResponseHeaders headers, TimeSpan fallback, TimeProvider timeProvider)
    {
        if (headers.RetryAfter is null) return fallback;

        if (headers.RetryAfter.Delta is { } delta)
            return delta > fallback ? delta : fallback;

        if (headers.RetryAfter.Date is { } date)
        {
            var wait = date - timeProvider.GetUtcNow();
            return wait > fallback ? wait : fallback;
        }

        return fallback;
    }
}
