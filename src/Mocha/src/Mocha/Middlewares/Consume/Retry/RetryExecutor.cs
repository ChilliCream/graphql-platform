using System.Collections.Immutable;

namespace Mocha;

/// <summary>
/// Executes an action with retry logic based on exception policy rules.
/// Returns normally on success or discard. Throws on dead-letter, no match, or exhausted retries.
/// </summary>
internal static class RetryExecutor
{
    public static ValueTask ExecuteAsync<TState>(
        ImmutableArray<ExceptionPolicyRule> rules,
        TState state,
        Func<TState, ValueTask> action,
        Action<TState, Exception, int, TimeSpan>? onRetry,
        Action<TState, Exception>? onDiscard,
        CancellationToken cancellationToken)
    {
        return ExecuteAsync(rules, state, action, onRetry, onDiscard, TimeProvider.System, cancellationToken);
    }

    public static async ValueTask ExecuteAsync<TState>(
        ImmutableArray<ExceptionPolicyRule> rules,
        TState state,
        Func<TState, ValueTask> action,
        Action<TState, Exception, int, TimeSpan>? onRetry,
        Action<TState, Exception>? onDiscard,
        TimeProvider timeProvider,
        CancellationToken cancellationToken,
        Action<TState, Exception>? onExhausted = null)
    {
        var attempts = 0;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                await action(state).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                // Match exception against policy rules.
                var rule = ExceptionPolicyMatcher.Match(rules, ex);

                // No matching rule - no policy for this exception, let it propagate.
                if (rule is null)
                {
                    throw;
                }

                // Discard: swallow the exception (always immediate, no retry chaining exists).
                if (rule.Terminal == TerminalAction.Discard)
                {
                    onDiscard?.Invoke(state, ex);
                    return;
                }

                // No retry configured for this rule, or retry explicitly disabled.
                // Terminal (e.g. DeadLetter) is metadata for the fault middleware downstream.
                if (rule.Retry is null or { Enabled: false })
                {
                    throw;
                }

                attempts++;

                // Use the rule's retry config (fully populated by the builder).
                var retryConfig = rule.Retry;

                if (attempts > (retryConfig.Attempts ?? RetryPolicyDefaults.Attempts))
                {
                    onExhausted?.Invoke(state, ex);
                    throw;
                }

                // Calculate delay.
                var delay = CalculateDelay(attempts, retryConfig);

                // Arm the timer before reporting the retry. Observers can advance a virtual clock.
                var wait = delay > TimeSpan.Zero
                    ? Task.Delay(delay, timeProvider, cancellationToken)
                    : Task.CompletedTask;
                onRetry?.Invoke(state, ex, attempts, delay);
                await wait.ConfigureAwait(false);
            }
        }
    }

    internal static TimeSpan CalculateDelay(int attempt, RetryPolicyConfig config)
    {
        // Explicit intervals take precedence.
        if (config.Intervals is { Length: > 0 } intervals)
        {
            var index = Math.Min(attempt - 1, intervals.Length - 1);
            return intervals[index];
        }

        // Calculate based on backoff type.
        var baseDelay = config.Delay ?? RetryPolicyDefaults.Delay;
        var backoff = config.Backoff ?? RetryPolicyDefaults.Backoff;
        var maxDelay = config.MaxDelay ?? RetryPolicyDefaults.MaxDelay;
        var useJitter = config.UseJitter ?? RetryPolicyDefaults.UseJitter;

        var delay = backoff switch
        {
            RetryBackoffType.Constant => baseDelay,
            RetryBackoffType.Linear => baseDelay * attempt,
            RetryBackoffType.Exponential => baseDelay * Math.Pow(2, attempt - 1),
            _ => baseDelay * Math.Pow(2, attempt - 1)
        };

        // Cap at max delay.
        if (delay > maxDelay)
        {
            delay = maxDelay;
        }

        // Add jitter: +/- 25%.
        if (useJitter)
        {
            var jitterRange = delay.TotalMilliseconds * 0.25;
            var jitter = ((Random.Shared.NextDouble() * 2) - 1) * jitterRange;
            delay = TimeSpan.FromMilliseconds(Math.Max(0, delay.TotalMilliseconds + jitter));
        }

        return delay;
    }
}
