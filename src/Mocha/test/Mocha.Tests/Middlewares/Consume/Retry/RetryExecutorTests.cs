using System.Collections.Immutable;
using System.Diagnostics;
using Microsoft.Extensions.Time.Testing;

namespace Mocha.Tests.Middlewares.Consume.Retry;

public sealed class RetryExecutorTests
{
    [Fact]
    public async Task ExecuteAsync_Should_Succeed_When_ActionDoesNotThrow()
    {
        // arrange
        var rules = BuildRules(p => p.On<InvalidOperationException>().Retry());
        var counter = new Counter();

        // act
        await RetryExecutor.ExecuteAsync(
            rules,
            counter,
            static (s) =>
            {
                s.Increment();
                return ValueTask.CompletedTask;
            },
            onRetry: null,
            onDiscard: null,
            cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(1, counter.Count);
    }

    [Fact]
    public async Task ExecuteAsync_Should_Throw_When_NoRuleMatchesException()
    {
        // arrange
        var rules = BuildRules(p => p.On<ArgumentException>().Retry());

        // act & assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RetryExecutor
                .ExecuteAsync(
                    rules,
                    0,
                    static (_) => throw new InvalidOperationException("no match"),
                    onRetry: null,
                    onDiscard: null,
                    cancellationToken: TestContext.Current.CancellationToken)
                .AsTask()
        );
    }

    [Fact]
    public async Task ExecuteAsync_Should_Return_When_TerminalIsDiscard()
    {
        // arrange
        var rules = BuildRules(p => p.On<InvalidOperationException>().Discard());

        // act - should not throw
        await RetryExecutor.ExecuteAsync(
            rules,
            0,
            static (_) => throw new InvalidOperationException("discard me"),
            onRetry: null,
            onDiscard: null,
            cancellationToken: TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ExecuteAsync_Should_Throw_When_TerminalIsDeadLetter()
    {
        // arrange
        var rules = BuildRules(p => p.On<InvalidOperationException>().DeadLetter());

        // act & assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RetryExecutor
                .ExecuteAsync(
                    rules,
                    0,
                    static (_) => throw new InvalidOperationException("dead letter"),
                    onRetry: null,
                    onDiscard: null,
                    cancellationToken: TestContext.Current.CancellationToken)
                .AsTask()
        );
    }

    [Fact]
    public async Task ExecuteAsync_Should_Throw_When_RetryIsDisabled()
    {
        // arrange - Redeliver() sets Retry.Enabled = false
        var rules = BuildRules(p => p.On<InvalidOperationException>().Redeliver());

        // act & assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RetryExecutor
                .ExecuteAsync(
                    rules,
                    0,
                    static (_) => throw new InvalidOperationException("no retry"),
                    onRetry: null,
                    onDiscard: null,
                    cancellationToken: TestContext.Current.CancellationToken)
                .AsTask()
        );
    }

    [Fact]
    public async Task ExecuteAsync_Should_RetryAndSucceed_When_ActionFailsThenSucceeds()
    {
        // arrange
        var rules = BuildRules(p =>
            p.On<InvalidOperationException>().Retry(3, TimeSpan.Zero, RetryBackoffType.Constant)
        );
        var counter = new Counter();

        // act
        await RetryExecutor.ExecuteAsync(
            rules,
            counter,
            static (s) =>
            {
                s.Increment();

                if (s.Count == 1)
                {
                    throw new InvalidOperationException("transient");
                }

                return ValueTask.CompletedTask;
            },
            onRetry: null,
            onDiscard: null,
            cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(2, counter.Count);
    }

    [Fact]
    public async Task ExecuteAsync_Should_Throw_When_AllRetriesExhausted()
    {
        // arrange
        var rules = BuildRules(p =>
            p.On<InvalidOperationException>().Retry(2, TimeSpan.Zero, RetryBackoffType.Constant)
        );
        var counter = new Counter();

        // act & assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RetryExecutor
                .ExecuteAsync(
                    rules,
                    counter,
                    static (s) =>
                    {
                        s.Increment();
                        throw new InvalidOperationException("always fails");
                    },
                    onRetry: null,
                    onDiscard: null,
                    cancellationToken: TestContext.Current.CancellationToken)
                .AsTask()
        );

        Assert.Equal(3, counter.Count);
    }

    [Fact]
    public async Task ExecuteAsync_Should_InvokeOnRetry_When_Retrying()
    {
        // arrange
        var rules = BuildRules(p =>
            p.On<InvalidOperationException>().Retry(3, TimeSpan.Zero, RetryBackoffType.Constant)
        );
        var counter = new Counter();
        var retryAttempts = new List<int>();

        // act
        await RetryExecutor.ExecuteAsync(
            rules,
            (Counter: counter, Attempts: retryAttempts),
            static (s) =>
            {
                s.Counter.Increment();

                if (s.Counter.Count <= 2)
                {
                    throw new InvalidOperationException("transient");
                }

                return ValueTask.CompletedTask;
            },
            onRetry: static (s, _, attempt, _) => s.Attempts.Add(attempt),
            onDiscard: null,
            cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(3, counter.Count);
        Assert.Equal(2, retryAttempts.Count);
        Assert.Equal(1, retryAttempts[0]);
        Assert.Equal(2, retryAttempts[1]);
    }

    [Fact]
    public async Task ExecuteAsync_Should_NotInvokeOnRetry_When_ActionSucceeds()
    {
        // arrange
        var rules = BuildRules(p =>
            p.On<InvalidOperationException>().Retry(3, TimeSpan.Zero, RetryBackoffType.Constant)
        );

        // act
        await RetryExecutor.ExecuteAsync(
            rules,
            0,
            static (_) => ValueTask.CompletedTask,
            onRetry: static (_, _, _, _) => throw new InvalidOperationException("should not be called"),
            onDiscard: null,
            cancellationToken: TestContext.Current.CancellationToken);
    }

    // -- CalculateDelay tests --

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    public void CalculateDelay_Should_ReturnConstantDelay_When_BackoffIsConstant(int attempt)
    {
        // arrange
        var config = new RetryPolicyConfig
        {
            Backoff = RetryBackoffType.Constant,
            Delay = TimeSpan.FromMilliseconds(100),
            UseJitter = false,
            MaxDelay = TimeSpan.FromSeconds(30)
        };

        // act
        var delay = RetryExecutor.CalculateDelay(attempt, config);

        // assert
        Assert.Equal(TimeSpan.FromMilliseconds(100), delay);
    }

    [Fact]
    public void CalculateDelay_Should_ReturnLinearDelay_When_BackoffIsLinear()
    {
        // arrange
        var config = new RetryPolicyConfig
        {
            Backoff = RetryBackoffType.Linear,
            Delay = TimeSpan.FromMilliseconds(100),
            UseJitter = false,
            MaxDelay = TimeSpan.FromSeconds(30)
        };

        // act & assert
        Assert.Equal(TimeSpan.FromMilliseconds(100), RetryExecutor.CalculateDelay(1, config));
        Assert.Equal(TimeSpan.FromMilliseconds(200), RetryExecutor.CalculateDelay(2, config));
        Assert.Equal(TimeSpan.FromMilliseconds(300), RetryExecutor.CalculateDelay(3, config));
    }

    [Fact]
    public void CalculateDelay_Should_ReturnExponentialDelay_When_BackoffIsExponential()
    {
        // arrange
        var config = new RetryPolicyConfig
        {
            Backoff = RetryBackoffType.Exponential,
            Delay = TimeSpan.FromMilliseconds(100),
            UseJitter = false,
            MaxDelay = TimeSpan.FromSeconds(30)
        };

        // act & assert
        Assert.Equal(TimeSpan.FromMilliseconds(100), RetryExecutor.CalculateDelay(1, config));
        Assert.Equal(TimeSpan.FromMilliseconds(200), RetryExecutor.CalculateDelay(2, config));
        Assert.Equal(TimeSpan.FromMilliseconds(400), RetryExecutor.CalculateDelay(3, config));
    }

    [Fact]
    public void CalculateDelay_Should_CapAtMaxDelay_When_DelayExceedsMax()
    {
        // arrange
        var config = new RetryPolicyConfig
        {
            Backoff = RetryBackoffType.Exponential,
            Delay = TimeSpan.FromSeconds(1),
            MaxDelay = TimeSpan.FromSeconds(2),
            UseJitter = false
        };

        // act
        var delay = RetryExecutor.CalculateDelay(10, config);

        // assert
        Assert.Equal(TimeSpan.FromSeconds(2), delay);
    }

    [Fact]
    public void CalculateDelay_Should_UseExplicitIntervals_When_IntervalsProvided()
    {
        // arrange
        var config = new RetryPolicyConfig
        {
            Intervals = [TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100)],
            UseJitter = false
        };

        // act & assert
        Assert.Equal(TimeSpan.FromMilliseconds(10), RetryExecutor.CalculateDelay(1, config));
        Assert.Equal(TimeSpan.FromMilliseconds(50), RetryExecutor.CalculateDelay(2, config));
        Assert.Equal(TimeSpan.FromMilliseconds(100), RetryExecutor.CalculateDelay(3, config));
    }

    [Fact]
    public void CalculateDelay_Should_ClampToLastInterval_When_AttemptExceedsIntervalCount()
    {
        // arrange
        var config = new RetryPolicyConfig
        {
            Intervals = [TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(50)],
            UseJitter = false
        };

        // act
        var delay = RetryExecutor.CalculateDelay(3, config);

        // assert
        Assert.Equal(TimeSpan.FromMilliseconds(50), delay);
    }

    // -- Multi-rule policy scenarios --

    [Fact]
    public async Task ExecuteAsync_Should_Discard_When_SpecificExceptionMatchesDiscardRule()
    {
        // arrange
        var rules = BuildRules(p =>
        {
            p.On<ArgumentException>().Retry(3, TimeSpan.Zero, RetryBackoffType.Constant);
            p.On<ArgumentNullException>().Discard();
        });
        var counter = new Counter();

        // act
        await RetryExecutor.ExecuteAsync(
            rules,
            counter,
            static (s) =>
            {
                s.Increment();
                throw new ArgumentNullException("param");
            },
            onRetry: null,
            onDiscard: null,
            cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(1, counter.Count);
    }

    [Fact]
    public async Task ExecuteAsync_Should_DeadLetter_When_SpecificExceptionMatchesDeadLetterRule()
    {
        // arrange
        var rules = BuildRules(p =>
        {
            p.On<Exception>().Retry(3, TimeSpan.Zero, RetryBackoffType.Constant);
            p.On<InvalidOperationException>().DeadLetter();
        });
        var counter = new Counter();

        // act & assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RetryExecutor
                .ExecuteAsync(
                    rules,
                    counter,
                    static (s) =>
                    {
                        s.Increment();
                        throw new InvalidOperationException("dead letter");
                    },
                    onRetry: null,
                    onDiscard: null,
                    cancellationToken: TestContext.Current.CancellationToken)
                .AsTask()
        );

        Assert.Equal(1, counter.Count);
    }

    [Fact]
    public async Task ExecuteAsync_Should_RetryWithBaseRule_When_DerivedExceptionHasNoSpecificRule()
    {
        // arrange
        var rules = BuildRules(p => p.On<Exception>().Retry(2, TimeSpan.Zero, RetryBackoffType.Constant));
        var counter = new Counter();

        // act & assert
        await Assert.ThrowsAsync<ArgumentException>(() =>
            RetryExecutor
                .ExecuteAsync(
                    rules,
                    counter,
                    static (s) =>
                    {
                        s.Increment();
                        throw new ArgumentException("derived");
                    },
                    onRetry: null,
                    onDiscard: null,
                    cancellationToken: TestContext.Current.CancellationToken)
                .AsTask()
        );

        Assert.Equal(3, counter.Count);
    }

    [Fact]
    public async Task ExecuteAsync_Should_UseMostSpecificRule_When_MultipleRulesMatch()
    {
        // arrange
        var rules = BuildRules(p =>
        {
            p.On<Exception>().Retry(5, TimeSpan.Zero, RetryBackoffType.Constant);
            p.On<InvalidOperationException>().Retry(1, TimeSpan.Zero, RetryBackoffType.Constant);
        });
        var counter = new Counter();

        // act & assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RetryExecutor
                .ExecuteAsync(
                    rules,
                    counter,
                    static (s) =>
                    {
                        s.Increment();
                        throw new InvalidOperationException("specific");
                    },
                    onRetry: null,
                    onDiscard: null,
                    cancellationToken: TestContext.Current.CancellationToken)
                .AsTask()
        );

        Assert.Equal(2, counter.Count);
    }

    [Fact]
    public async Task ExecuteAsync_Should_Discard_When_PredicateMatches()
    {
        // arrange
        var rules = BuildRules(p =>
            p.On<InvalidOperationException>(static ex => ex.Message.Contains("transient")).Discard()
        );

        // act - should not throw
        await RetryExecutor.ExecuteAsync(
            rules,
            0,
            static (_) => throw new InvalidOperationException("transient failure"),
            onRetry: null,
            onDiscard: null,
            cancellationToken: TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ExecuteAsync_Should_Throw_When_PredicateDoesNotMatch()
    {
        // arrange
        var rules = BuildRules(p =>
            p.On<InvalidOperationException>(static ex => ex.Message.Contains("transient")).Discard()
        );

        // act & assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RetryExecutor
                .ExecuteAsync(
                    rules,
                    0,
                    static (_) => throw new InvalidOperationException("permanent failure"),
                    onRetry: null,
                    onDiscard: null,
                    cancellationToken: TestContext.Current.CancellationToken)
                .AsTask()
        );
    }

    [Fact]
    public async Task ExecuteAsync_Should_RetryThenDiscard_When_DifferentExceptionsThrown()
    {
        // arrange
        var rules = BuildRules(p =>
        {
            p.On<InvalidOperationException>().Retry(3, TimeSpan.Zero, RetryBackoffType.Constant);
            p.On<ArgumentException>().Discard();
        });
        var counter = new Counter();

        // act
        await RetryExecutor.ExecuteAsync(
            rules,
            counter,
            static (s) =>
            {
                s.Increment();

                if (s.Count == 1)
                {
                    throw new InvalidOperationException("retry this");
                }

                throw new ArgumentException("discard this");
            },
            onRetry: null,
            onDiscard: null,
            cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(2, counter.Count);
    }

    [Fact]
    public async Task ExecuteAsync_Should_RetryThenSucceed_When_ExceptionChangesOnRetry()
    {
        // arrange
        var rules = BuildRules(p =>
            p.On<InvalidOperationException>().Retry(3, TimeSpan.Zero, RetryBackoffType.Constant)
        );
        var counter = new Counter();

        // act
        await RetryExecutor.ExecuteAsync(
            rules,
            counter,
            static (s) =>
            {
                s.Increment();

                if (s.Count <= 2)
                {
                    throw new InvalidOperationException("transient");
                }

                return ValueTask.CompletedTask;
            },
            onRetry: null,
            onDiscard: null,
            cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(3, counter.Count);
    }

    [Fact]
    public async Task ExecuteAsync_Should_Throw_When_RulesListIsEmpty()
    {
        // arrange
        var rules = BuildRules(_ => { });

        // act & assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RetryExecutor
                .ExecuteAsync(
                    rules,
                    0,
                    static (_) => throw new InvalidOperationException("no rules"),
                    onRetry: null,
                    onDiscard: null,
                    cancellationToken: TestContext.Current.CancellationToken)
                .AsTask()
        );
    }

    [Fact]
    public async Task ExecuteAsync_Should_RetryExactlyConfiguredAttempts_When_AlwaysFailing()
    {
        // arrange
        var rules = BuildRules(p => p.On<Exception>().Retry(5, TimeSpan.Zero, RetryBackoffType.Constant));
        var counter = new Counter();

        // act & assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RetryExecutor
                .ExecuteAsync(
                    rules,
                    counter,
                    static (s) =>
                    {
                        s.Increment();
                        throw new InvalidOperationException("always fails");
                    },
                    onRetry: null,
                    onDiscard: null,
                    cancellationToken: TestContext.Current.CancellationToken)
                .AsTask()
        );

        Assert.Equal(6, counter.Count);
    }

    [Fact]
    public async Task ExecuteAsync_Should_TrackCorrectAttemptNumbers_When_Retrying()
    {
        // arrange
        var rules = BuildRules(p => p.On<Exception>().Retry(4, TimeSpan.Zero, RetryBackoffType.Constant));
        var counter = new Counter();
        var retryAttempts = new List<int>();

        // act & assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RetryExecutor
                .ExecuteAsync(
                    rules,
                    (Counter: counter, Attempts: retryAttempts),
                    static (s) =>
                    {
                        s.Counter.Increment();
                        throw new InvalidOperationException("always fails");
                    },
                    onRetry: static (s, _, attempt, _) => s.Attempts.Add(attempt),
                    onDiscard: null,
                    cancellationToken: TestContext.Current.CancellationToken)
                .AsTask()
        );

        Assert.Equal([1, 2, 3, 4], retryAttempts);
    }

    [Fact]
    public async Task ExecuteAsync_Should_UseDefaultAttempts_When_ParameterlessRetry()
    {
        // arrange - parameterless Retry() uses RetryPolicyDefaults.Attempts (3)
        var rules = BuildRules(p => p.On<Exception>().Retry());
        var counter = new Counter();

        // act & assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RetryExecutor
                .ExecuteAsync(
                    rules,
                    counter,
                    static (s) =>
                    {
                        s.Increment();
                        throw new InvalidOperationException("always fails");
                    },
                    onRetry: null,
                    onDiscard: null,
                    cancellationToken: TestContext.Current.CancellationToken)
                .AsTask()
        );

        // RetryPolicyDefaults.Attempts is 3, so 1 original + 3 retries = 4
        Assert.Equal(4, counter.Count);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ThrowOperationCanceled_When_CancellationRequestedDuringDelay()
    {
        // arrange
        var rules = BuildRules(p => p.On<Exception>().Retry(3, TimeSpan.FromSeconds(10), RetryBackoffType.Constant));
        using var cts = new CancellationTokenSource();
        var counter = new Counter();

        // act
        var execution = RetryExecutor.ExecuteAsync(
            rules,
            counter,
            static s =>
            {
                s.Increment();
                throw new InvalidOperationException("fail");
            },
            onRetry: null,
            onDiscard: null,
            cts.Token).AsTask();
        await cts.CancelAsync();

        // assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution);
        Assert.Equal(1, counter.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_Should_PropagateFailure_When_ActionCancelsProcessing(bool discard)
    {
        // arrange
        var rules = BuildRules(p =>
        {
            if (discard)
            {
                p.On<Exception>().Discard();
            }
            else
            {
                p.On<Exception>().Retry(3, TimeSpan.Zero, RetryBackoffType.Constant);
            }
        });
        using var cts = new CancellationTokenSource();
        var counter = new Counter();
        var failure = new InvalidOperationException("Cancelled attempt");

        // act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => RetryExecutor.ExecuteAsync(
            rules,
            counter,
            s =>
            {
                s.Increment();
                cts.Cancel();
                throw failure;
            },
            onRetry: null,
            onDiscard: null,
            cts.Token).AsTask());

        // assert
        Assert.Same(failure, exception);
        Assert.Equal(1, counter.Count);
    }

    [Fact]
    public async Task ExecuteAsync_Should_WaitForDelay_When_RetryDelayIsConfigured()
    {
        // arrange
        var rules = BuildRules(p =>
            p.On<InvalidOperationException>().Retry(1, TimeSpan.FromMilliseconds(200), RetryBackoffType.Constant)
        );
        var counter = new Counter();
        var sw = Stopwatch.StartNew();

        // act & assert - the executor should wait for the retry delay before the second attempt
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RetryExecutor
                .ExecuteAsync(
                    rules,
                    counter,
                    static (s) =>
                    {
                        s.Increment();
                        throw new InvalidOperationException("fail");
                    },
                    onRetry: null,
                    onDiscard: null,
                    cancellationToken: TestContext.Current.CancellationToken)
                .AsTask()
        );

        sw.Stop();

        // assert - delay of at least 200ms should have been applied
        Assert.Equal(2, counter.Count);
        Assert.True(sw.Elapsed >= TimeSpan.FromMilliseconds(150),
            $"Expected delay of ~200ms but elapsed was {sw.Elapsed.TotalMilliseconds}ms");
    }

    [Fact]
    public async Task ExecuteAsync_Should_RetryWithExplicitIntervals_When_IntervalsConfigured()
    {
        // arrange
        var rules = BuildRules(p => p.On<Exception>().Retry([TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero]));
        var counter = new Counter();

        // act
        await RetryExecutor.ExecuteAsync(
            rules,
            counter,
            static (s) =>
            {
                s.Increment();

                if (s.Count <= 2)
                {
                    throw new InvalidOperationException("transient");
                }

                return ValueTask.CompletedTask;
            },
            onRetry: null,
            onDiscard: null,
            cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(3, counter.Count);
    }

    [Fact]
    public async Task ExecuteAsync_Should_PropagateOriginalException_When_RetriesExhausted()
    {
        // arrange
        var rules = BuildRules(p => p.On<Exception>().Retry(1, TimeSpan.Zero, RetryBackoffType.Constant));

        // act & assert
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RetryExecutor
                .ExecuteAsync(
                    rules,
                    0,
                    static (_) => throw new InvalidOperationException("specific message"),
                    onRetry: null,
                    onDiscard: null,
                    cancellationToken: TestContext.Current.CancellationToken)
                .AsTask()
        );

        Assert.Equal("specific message", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_Should_UseDefaultPolicy_When_DefaultConfigured()
    {
        // arrange - Default() is equivalent to On<Exception>()
        var rules = BuildRules(p => p.Default().Retry(2, TimeSpan.Zero, RetryBackoffType.Constant));
        var counter = new Counter();

        // act & assert
        await Assert.ThrowsAsync<ArgumentException>(() =>
            RetryExecutor
                .ExecuteAsync(
                    rules,
                    counter,
                    static (s) =>
                    {
                        s.Increment();
                        throw new ArgumentException("caught by default");
                    },
                    onRetry: null,
                    onDiscard: null,
                    cancellationToken: TestContext.Current.CancellationToken)
                .AsTask()
        );

        Assert.Equal(3, counter.Count);
    }

    [Fact]
    public async Task ExecuteAsync_Should_OverrideDefaultWithSpecific_When_BothConfigured()
    {
        // arrange
        var rules = BuildRules(p =>
        {
            p.Default().Retry(5, TimeSpan.Zero, RetryBackoffType.Constant);
            p.On<InvalidOperationException>().Discard();
        });
        var counter = new Counter();

        // act - InvalidOperationException should be discarded, not retried
        await RetryExecutor.ExecuteAsync(
            rules,
            counter,
            static (s) =>
            {
                s.Increment();
                throw new InvalidOperationException("discarded despite default retry");
            },
            onRetry: null,
            onDiscard: null,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(1, counter.Count);
    }

    [Fact]
    public async Task ExecuteAsync_Should_FallThroughToDefault_When_NoSpecificRuleMatches()
    {
        // arrange
        var rules = BuildRules(p =>
        {
            p.On<InvalidOperationException>().Discard();
            p.Default().Retry(2, TimeSpan.Zero, RetryBackoffType.Constant);
        });
        var counter = new Counter();

        // act & assert - ArgumentException falls through to Default (Exception) rule
        await Assert.ThrowsAsync<ArgumentException>(() =>
            RetryExecutor
                .ExecuteAsync(
                    rules,
                    counter,
                    static (s) =>
                    {
                        s.Increment();
                        throw new ArgumentException("falls to default");
                    },
                    onRetry: null,
                    onDiscard: null,
                    cancellationToken: TestContext.Current.CancellationToken)
                .AsTask()
        );

        Assert.Equal(3, counter.Count);
    }

    [Fact]
    public async Task ExecuteAsync_Should_RetryThenThrow_When_RetryWithThenDeadLetter()
    {
        // arrange - ThenDeadLetter() is metadata for fault middleware,
        // the executor should still retry before propagating.
        var rules = BuildRules(p =>
            p.On<InvalidOperationException>().Retry(2, TimeSpan.Zero, RetryBackoffType.Constant).ThenDeadLetter()
        );
        var counter = new Counter();

        // act & assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RetryExecutor
                .ExecuteAsync(
                    rules,
                    counter,
                    static (s) =>
                    {
                        s.Increment();
                        throw new InvalidOperationException("exhaust then dead letter");
                    },
                    onRetry: null,
                    onDiscard: null,
                    cancellationToken: TestContext.Current.CancellationToken)
                .AsTask()
        );

        // 1 original + 2 retries = 3
        Assert.Equal(3, counter.Count);
    }

    [Fact]
    public async Task ExecuteAsync_Should_RetryThenThrow_When_FullChainConfigured()
    {
        // arrange - Retry(2).ThenRedeliver().ThenDeadLetter()
        // The executor only handles retry; redelivery and terminal are for other layers.
        var rules = BuildRules(p =>
            p.On<InvalidOperationException>()
                .Retry(2, TimeSpan.Zero, RetryBackoffType.Constant)
                .ThenRedeliver()
                .ThenDeadLetter()
        );
        var counter = new Counter();

        // act & assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RetryExecutor
                .ExecuteAsync(
                    rules,
                    counter,
                    static (s) =>
                    {
                        s.Increment();
                        throw new InvalidOperationException("full chain");
                    },
                    onRetry: null,
                    onDiscard: null,
                    cancellationToken: TestContext.Current.CancellationToken)
                .AsTask()
        );

        // 1 original + 2 retries = 3
        Assert.Equal(3, counter.Count);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ArmDelayBeforeOnRetry_When_OnRetryAdvancesTheClock()
    {
        // arrange
        var delay = TimeSpan.FromMinutes(5);
        var rules = BuildRules(p => p.On<InvalidOperationException>().Retry([delay, delay]));
        var clock = new CountingTimeProvider();
        var counter = new Counter();
        var timersAtRetry = new List<int>();

        // act
        var execution = RetryExecutor.ExecuteAsync(
            rules,
            counter,
            static s =>
            {
                s.Increment();
                return s.Count <= 2
                    ? throw new InvalidOperationException("transient")
                    : ValueTask.CompletedTask;
            },
            onRetry: (_, _, _, retryDelay) =>
            {
                timersAtRetry.Add(clock.TimersCreated);
                clock.Advance(retryDelay);
            },
            onDiscard: null,
            clock,
            TestContext.Current.CancellationToken).AsTask();
        await execution.WaitAsync(s_bound, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal([1, 2], timersAtRetry);
        Assert.Equal(3, counter.Count);
    }

    [Fact]
    public async Task ExecuteAsync_Should_HoldTheNextAttempt_Until_ClockReachesTheDelay()
    {
        // arrange
        var delay = TimeSpan.FromMinutes(5);
        var rules = BuildRules(p => p.On<InvalidOperationException>().Retry([delay]));
        var clock = new CountingTimeProvider();
        var counter = new Counter();
        var delays = new List<TimeSpan>();

        // act
        var execution = RetryExecutor.ExecuteAsync(
            rules,
            counter,
            static s =>
            {
                s.Increment();
                return s.Count == 1
                    ? throw new InvalidOperationException("transient")
                    : ValueTask.CompletedTask;
            },
            onRetry: (_, _, _, retryDelay) => delays.Add(retryDelay),
            onDiscard: null,
            clock,
            TestContext.Current.CancellationToken).AsTask();
        clock.Advance(delay - TimeSpan.FromTicks(1));
        var attemptsBeforeDelayElapsed = counter.Count;
        var completedBeforeDelayElapsed = execution.IsCompleted;
        clock.Advance(TimeSpan.FromTicks(1));
        await execution.WaitAsync(s_bound, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal([delay], delays);
        Assert.Equal(1, attemptsBeforeDelayElapsed);
        Assert.False(completedBeforeDelayElapsed);
        Assert.Equal(2, counter.Count);
        Assert.Equal(1, clock.TimersCreated);
    }

    [Fact]
    public async Task ExecuteAsync_Should_NotCreateTimer_When_DelayIsZero()
    {
        // arrange
        var rules = BuildRules(p =>
            p.On<InvalidOperationException>().Retry(2, TimeSpan.Zero, RetryBackoffType.Constant));
        var clock = new CountingTimeProvider();
        var counter = new Counter();
        var delays = new List<TimeSpan>();

        // act
        var execution = RetryExecutor.ExecuteAsync(
            rules,
            counter,
            static s =>
            {
                s.Increment();
                return s.Count <= 2
                    ? throw new InvalidOperationException("transient")
                    : ValueTask.CompletedTask;
            },
            onRetry: (_, _, _, retryDelay) => delays.Add(retryDelay),
            onDiscard: null,
            clock,
            TestContext.Current.CancellationToken).AsTask();
        await execution.WaitAsync(s_bound, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal([TimeSpan.Zero, TimeSpan.Zero], delays);
        Assert.Equal(0, clock.TimersCreated);
        Assert.Equal(3, counter.Count);
    }

    [Fact]
    public async Task ExecuteAsync_Should_CancelTheArmedDelay_When_CancellationIsRequested()
    {
        // arrange
        var rules = BuildRules(p =>
            p.On<InvalidOperationException>().Retry(2, TimeSpan.FromMinutes(5), RetryBackoffType.Constant));
        var clock = new CountingTimeProvider();
        var counter = new Counter();
        var calls = new List<string>();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        // act
        var execution = RetryExecutor.ExecuteAsync(
            rules,
            counter,
            static s =>
            {
                s.Increment();
                throw new InvalidOperationException("fail");
            },
            onRetry: (_, _, _, _) => calls.Add("retry"),
            onDiscard: (_, _) => calls.Add("discard"),
            clock,
            cts.Token,
            onExhausted: (_, _) => calls.Add("exhausted")).AsTask();
        await cts.CancelAsync();

        // assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => execution.WaitAsync(s_bound, TestContext.Current.CancellationToken));
        Assert.Equal(["retry"], calls);
        Assert.Equal(1, counter.Count);
        Assert.Equal(1, clock.TimersCreated);
    }

    [Fact]
    public async Task ExecuteAsync_Should_PropagateCallbackFailure_When_OnRetryThrows()
    {
        // arrange
        var rules = BuildRules(p =>
            p.On<InvalidOperationException>().Retry(2, TimeSpan.FromMinutes(5), RetryBackoffType.Constant));
        var clock = new CountingTimeProvider();
        var counter = new Counter();
        var failure = new NotSupportedException("The observer failed.");

        // act
        var exception = await Assert.ThrowsAsync<NotSupportedException>(() => RetryExecutor.ExecuteAsync(
            rules,
            counter,
            static s =>
            {
                s.Increment();
                throw new InvalidOperationException("fail");
            },
            onRetry: (_, _, _, _) => throw failure,
            onDiscard: null,
            clock,
            TestContext.Current.CancellationToken).AsTask());

        // assert
        Assert.Same(failure, exception);
        Assert.Equal(1, counter.Count);
        Assert.Equal(1, clock.TimersCreated);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_Should_InvokeOnExhaustedOnceAfterTheLastRetry_When_RetriesAreExhausted(
        bool thenDeadLetter)
    {
        // arrange
        var rules = BuildRules(p =>
        {
            var retry = p.On<InvalidOperationException>().Retry(2, TimeSpan.Zero, RetryBackoffType.Constant);
            if (thenDeadLetter)
            {
                retry.ThenDeadLetter();
            }
        });
        var counter = new Counter();
        var calls = new List<string>();
        var exhausted = new List<(Counter State, Exception Exception, int Attempts)>();

        // act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => RetryExecutor.ExecuteAsync(
            rules,
            counter,
            static s =>
            {
                s.Increment();
                throw new InvalidOperationException($"attempt {s.Count}");
            },
            onRetry: (_, _, attempt, _) => calls.Add($"retry {attempt}"),
            onDiscard: (_, _) => calls.Add("discard"),
            TimeProvider.System,
            TestContext.Current.CancellationToken,
            onExhausted: (state, error) =>
            {
                calls.Add("exhausted");
                exhausted.Add((state, error, state.Count));
            }).AsTask());

        // assert
        Assert.Equal(["retry 1", "retry 2", "exhausted"], calls);
        var call = Assert.Single(exhausted);
        Assert.Same(counter, call.State);
        Assert.Same(exception, call.Exception);
        Assert.Equal("attempt 3", exception.Message);
        Assert.Equal(3, call.Attempts);
    }

    [Fact]
    public async Task ExecuteAsync_Should_InvokeOnExhaustedWithoutRetry_When_RetryAllowsZeroAttempts()
    {
        // arrange
        var rules = BuildRules(p => p.On<InvalidOperationException>().Retry(0));
        var counter = new Counter();
        var calls = new List<string>();

        // act
        await Assert.ThrowsAsync<InvalidOperationException>(() => RetryExecutor.ExecuteAsync(
            rules,
            counter,
            static s =>
            {
                s.Increment();
                throw new InvalidOperationException("fail");
            },
            onRetry: (_, _, _, _) => calls.Add("retry"),
            onDiscard: null,
            TimeProvider.System,
            TestContext.Current.CancellationToken,
            onExhausted: (_, _) => calls.Add("exhausted")).AsTask());

        // assert
        Assert.Equal(["exhausted"], calls);
        Assert.Equal(1, counter.Count);
    }

    [Theory]
    [InlineData("success")]
    [InlineData("success after retry")]
    [InlineData("discard")]
    [InlineData("no rule")]
    [InlineData("retry disabled")]
    [InlineData("dead letter")]
    [InlineData("attempt cancels")]
    public async Task ExecuteAsync_Should_NotInvokeOnExhausted_When_RetriesAreNotExhausted(string scenario)
    {
        // arrange
        var rules = BuildRules(p =>
        {
            switch (scenario)
            {
                case "discard":
                    p.On<InvalidOperationException>().Discard();
                    break;
                case "no rule":
                    p.On<ArgumentException>().Retry(1, TimeSpan.Zero, RetryBackoffType.Constant);
                    break;
                case "retry disabled":
                    p.On<InvalidOperationException>().Redeliver();
                    break;
                case "dead letter":
                    p.On<InvalidOperationException>().DeadLetter();
                    break;
                default:
                    p.On<InvalidOperationException>().Retry(3, TimeSpan.Zero, RetryBackoffType.Constant);
                    break;
            }
        });
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var counter = new Counter();
        var exhausted = 0;
        var failures = scenario switch
        {
            "success" => 0,
            "success after retry" => 1,
            _ => int.MaxValue
        };

        // act
        var error = await Record.ExceptionAsync(() => RetryExecutor.ExecuteAsync(
            rules,
            counter,
            s =>
            {
                s.Increment();
                if (s.Count > failures)
                {
                    return ValueTask.CompletedTask;
                }

                if (scenario == "attempt cancels")
                {
                    cts.Cancel();
                }

                throw new InvalidOperationException("fail");
            },
            onRetry: null,
            onDiscard: null,
            TimeProvider.System,
            cts.Token,
            onExhausted: (_, _) => exhausted++).AsTask());

        // assert
        Assert.Equal(0, exhausted);
        Assert.Equal(scenario is "success" or "success after retry" or "discard", error is null);
        Assert.Equal(scenario == "success after retry" ? 2 : 1, counter.Count);
    }

    // -- Helpers --

    private static readonly TimeSpan s_bound = TimeSpan.FromSeconds(30);

    private sealed class CountingTimeProvider : FakeTimeProvider
    {
        private int _timersCreated;

        public int TimersCreated => Volatile.Read(ref _timersCreated);

        public override ITimer CreateTimer(
            TimerCallback callback,
            object? state,
            TimeSpan dueTime,
            TimeSpan period)
        {
            Interlocked.Increment(ref _timersCreated);
            return base.CreateTimer(callback, state, dueTime, period);
        }
    }

    private static ImmutableArray<ExceptionPolicyRule> BuildRules(Action<ExceptionPolicyOptions> configure)
    {
        var feature = new ExceptionPolicyFeature();
        feature.Configure(configure);
        return [.. feature.Rules];
    }

    private sealed class Counter
    {
        public int Count { get; private set; }

        public void Increment() => Count++;
    }
}
