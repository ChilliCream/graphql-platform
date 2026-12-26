using System.Runtime.CompilerServices;
using static Foam.Flow;

namespace Foam.Tests;

public sealed class OrElseTests
{
    [Fact]
    public async Task OrElse_Should_RunTheFallback_When_TheSourceFails()
    {
        // arrange
        IStep<int> source = (Result<int>)Error(new Missing(42));
        var step = source.OrElse(Ok(7));

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(7, result.Value);
    }

    [Fact]
    public async Task OrElse_Should_RunTheConcreteStep_When_AnArmMatches()
    {
        // arrange
        IStep<int> source = (Result<int>)Error(new Missing(42));
        var step = source.OrElse(error =>
            error switch
            {
                Missing e => new Load(e.Id),
                _ => error
            }
        );

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(42, result.Value);
    }

    [Fact]
    public async Task OrElse_Should_KeepTheDeclaredType_When_TheErrorIsPassedOn()
    {
        // arrange
        var payload = new Denied();
        IStep<int> source = (Result<int>)Error<Rejected>(payload);
        var step = source.OrElse(error =>
            error switch
            {
                Missing e => new Load(e.Id),
                _ => error
            }
        );

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Same(payload, result.Error.Value);
        Assert.Equal(typeof(Rejected), result.Error.Type);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OrElse_Should_RespectTheGuard_When_TheArmReturnsAnInterfaceStep(bool retry)
    {
        // arrange
        var payload = new Offline(retry);
        IStep<int> source = (Result<int>)Error(payload);
        var step = source.OrElse(error =>
            error switch
            {
                Offline e when e.CanRetry => Backup(),
                _ => error
            }
        );

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        if (retry)
        {
            Assert.Equal(7, result.Value);
        }
        else
        {
            Assert.Same(payload, result.Error.Value);
        }
    }

    [Fact]
    public async Task OrElse_Should_MatchTheBaseArm_When_ThePayloadIsDerived()
    {
        // arrange
        IStep<int> source = (Result<int>)Error(new Denied());
        var step = source.OrElse(error =>
            error switch
            {
                Rejected => new Load(7),
                _ => error
            }
        );

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(7, result.Value);
    }

    [Fact]
    public async Task OrElse_Should_RunTheMatchingArm_When_TheSwitchHasNoDefault()
    {
        // arrange
        IStep<int> source = (Result<int>)Error(new Missing(42));
#pragma warning disable CS8509 // The runtime accepts an incomplete non-inline handler.
        Func<object, object> handler = error =>
            error switch
            {
                Missing e => new Load(e.Id)
            };
#pragma warning restore CS8509
        var step = source.OrElse(handler);

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(42, result.Value);
    }

    [Fact]
    public async Task OrElse_Should_NotHandleTheReplacement_When_TheArmReturnsACastFailure()
    {
        // arrange
        var replacement = new Missing(7);
        IStep<int> source = (Result<int>)Error(new Missing(42));
        var handled = 0;
        var step = source.OrElse(error =>
        {
            handled++;
            return error switch
            {
                Missing => (Result<int>)Error(replacement),
                _ => error
            };
        });

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(1, handled);
        Assert.Same(replacement, result.Error.Value);
        Assert.Equal(typeof(Missing), result.Error.Type);
    }

    [Fact]
    public async Task OrElse_Should_PassTheOriginalThrough_When_TheHandlerReturnsItDirectly()
    {
        // arrange
        var payload = new Denied();
        IStep<int> source = (Result<int>)Error<Rejected>(payload);
        var step = source.OrElse(error => error);

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Same(payload, result.Error.Value);
        Assert.Equal(typeof(Rejected), result.Error.Type);
    }

    [Fact]
    public async Task OrElse_Should_ReportAnInvalidResult_When_TheArmReturnsAPlainError()
    {
        // arrange
        IStep<int> source = (Result<int>)Error(new Missing(42));
        Func<object, object> handler = error =>
            error switch
            {
                Missing => new Denied(),
                _ => error
            };
        var step = source.OrElse(handler);

        // act
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Equal("FOAM924", thrown.Data["foam.code"]);
    }

    [Fact]
    public async Task OrElse_Should_NotInvokeTheHandler_When_TheSourceSucceeds()
    {
        // arrange
        IStep<int> source = Ok(42);
        var step = source.OrElse(_ => throw new InvalidOperationException("Handler should not run."));

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(42, result.Value);
    }

    [Fact]
    public async Task OrElse_Should_NotInvokeTheHandler_When_TheSourceThrows()
    {
        // arrange
        var exception = new InvalidOperationException("Source threw.");
        IStep<int> source = new ThrowingStep(exception);
        var step = source.OrElse(_ => throw new InvalidOperationException("Handler should not run."));

        // act
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Same(exception, thrown);
    }

    [Fact]
    public async Task OrElse_Should_NotInvokeSourceOrHandler_When_TheCallerIsCanceled()
    {
        // arrange
        var token = new CancellationToken(canceled: true);
        IStep<int> source = new ThrowingStep(new InvalidOperationException("Source should not run."));
        var step = source.OrElse(_ => throw new InvalidOperationException("Handler should not run."));

        // act
        var thrown = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await TestExecutor.ExecuteAsync(step, cancellationToken: token)
        );

        // assert
        Assert.Equal(token, thrown.CancellationToken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_Should_HideFoamFrames_When_OrElseUserCodeThrows(bool fromSelectedStep)
    {
        // arrange
        IStep<int> source = (Result<int>)Error(new Missing(42));
        var step = fromSelectedStep
            ? source.OrElse(error =>
                error switch
                {
                    Missing => new ThrowingArm(),
                    _ => error
                }
            )
            : source.OrElse(static _ => ThrowFromHandler());

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken)
        );

        // assert
        var trace = error.StackTrace!;
        Assert.Contains(fromSelectedStep ? nameof(ThrowingArm) : nameof(ThrowFromHandler), trace);
        Assert.Contains(nameof(ExecuteAsync_Should_HideFoamFrames_When_OrElseUserCodeThrows), trace);
        Assert.DoesNotMatch(@"(?m)^\s+at Foam\.(?!Tests\.)", trace);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrElse_Should_RunTheSelectedStepOnceInTheCallerContext_When_TheArmMatches(bool suspend)
    {
        // arrange
        var service = new RecoveryService();
        var resource = new RecoveryResource();
        var ambient = new AsyncLocal<int> { Value = 42 };
        var probe = new RecoveryProbe();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new AwaitFailure(suspend ? gate.Task : Task.CompletedTask);
        var step = Provide(
            source.OrElse(error =>
                error switch
                {
                    Missing => new ReadRecoveryContext(probe, ambient),
                    _ => error
                }
            ),
            resource);

        // act
        var pending = TestExecutor.ExecuteAsync(
            step,
            new RecoveryServices(service),
            TestContext.Current.CancellationToken);
        var suspended = !pending.IsCompleted;
        gate.SetResult();
        await pending;

        // assert
        Assert.Equal(suspend, suspended);
        Assert.Equal(1, probe.Calls);
        Assert.Same(service, probe.Service);
        Assert.Equal(42, probe.Ambient);
        Assert.Same(resource, probe.Resource);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrElse_Should_RunEitherArmType_When_TheHandlerCancelsTheToken(bool structArm)
    {
        // arrange
        using var cancellation = new CancellationTokenSource();
        IStep<int> source = (Result<int>)Error(new Missing(42));
        var calls = 0;
        var fallback = new CountedStep(() => calls++);
        IStep<int> interfaceStep = fallback;
        var step = source.OrElse(error =>
        {
            cancellation.Cancel();
            if (structArm)
            {
                return error switch
                {
                    Missing => fallback,
                    _ => error
                };
            }

            return error switch
            {
                Missing => interfaceStep,
                _ => error
            };
        });

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: cancellation.Token);

        // assert
        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal(1, calls);
        Assert.Equal(7, result.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrElse_Should_ReportAnInvalidResult_When_TheHandlerSelectsNull(bool useSwitch)
    {
        // arrange
        IStep<int> source = (Result<int>)Error(new Missing(42));
        Func<object, object> handler = useSwitch
            ? error =>
                error switch
                {
                    Missing => null!,
                    _ => error
                }
            : _ => null!;
        var step = source.OrElse(handler);

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Equal("FOAM924", error.Data["foam.code"]);
        Assert.Contains("OrElse returned null. Return a step of the source's result type", error.Message);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IStep<int> ThrowFromHandler() => throw new InvalidOperationException("Handler failed.");

    private sealed record Missing(int Id);

    private sealed record Offline(bool CanRetry);

    private static IStep<int> Backup() => Ok(7);

    private sealed record ThrowingStep(Exception Error) : IStep<int>
    {
        private static readonly Plan<ThrowingStep, int> s_plan = new(
            PlanNode.LeafAsync<ThrowingStep, int>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private ValueTask<Result<int>> Execute(StepContext context) => throw Error;
    }

    private record Rejected;

    private sealed record Denied : Rejected;

    private sealed class RecoveryService;

    private sealed class RecoveryResource;

    private sealed class RecoveryServices(RecoveryService service) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(RecoveryService) ? service : null;
    }

    private sealed class RecoveryProbe
    {
        public int Calls { get; set; }
        public RecoveryService? Service { get; set; }
        public int Ambient { get; set; }
        public RecoveryResource? Resource { get; set; }
    }

    private sealed record AwaitFailure(Task Gate) : IStep<int>
    {
        private static readonly Plan<AwaitFailure, int> s_plan = new(
            PlanNode.LeafAsync<AwaitFailure, int>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private async ValueTask<Result<int>> Execute(StepContext context)
        {
            await Gate.ConfigureAwait(false);
            return Error(new Missing(42));
        }
    }

    private readonly record struct ReadRecoveryContext(RecoveryProbe Probe, AsyncLocal<int> Ambient) : IStep<int>
    {
        private static readonly Plan<ReadRecoveryContext, int> s_plan = new(
            PlanNode.LeafAsync<ReadRecoveryContext, int>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private ValueTask<Result<int>> Execute(StepContext context)
        {
            Probe.Calls++;
            Probe.Service = context.Get<RecoveryService>();
            Probe.Ambient = Ambient.Value;
            Probe.Resource = context.GetScoped<RecoveryResource>();
            return new(Ok(7));
        }
    }

    private readonly record struct ThrowingArm : IStep<int>
    {
        private static readonly Plan<ThrowingArm, int> s_plan = new(
            PlanNode.LeafAsync<ThrowingArm, int>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<int> IStep<int>.Plan => s_plan;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private ValueTask<Result<int>> Execute(StepContext context)
            => throw new InvalidOperationException("Step failed.");
    }

    private readonly record struct CountedStep(Action RecordCall) : IStep<int>
    {
        private static readonly Plan<CountedStep, int> s_plan = new(
            PlanNode.LeafAsync<CountedStep, int>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private ValueTask<Result<int>> Execute(StepContext context)
        {
            RecordCall();
            return new(Ok(7));
        }
    }

    private readonly record struct Load(int Value) : IStep<int>
    {
        private static readonly Plan<Load, int> s_plan = new(
            PlanNode.LeafAsync<Load, int>(static (ref step, context) => step.Execute(context), CallContract.Empty, []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private ValueTask<Result<int>> Execute(StepContext context) => new(Ok(Value));
    }
}
