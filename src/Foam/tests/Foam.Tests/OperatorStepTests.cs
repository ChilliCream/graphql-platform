using System.Reflection;
using System.Runtime.CompilerServices;
using static Foam.Flow;

namespace Foam.Tests;

public sealed class OperatorStepTests
{
    [Fact]
    public async Task Map_Should_ReturnTheNewValue_When_TheSourceSucceeds()
    {
        // arrange
        var source = new TestStep<int>(static () => Flow.Ok(7));
        var step = source.Map(static value => value.ToString());

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal("7", result.Value);
    }

    [Fact]
    public async Task Map_Should_KeepTheFailure_When_TheSourceFails()
    {
        // arrange
        var failure = new TestFailure();
        var source = new TestStep<int>(() => Flow.Error(failure));
        var step = source.Map<int, string>(static _ => throw new InvalidOperationException("Must not run."));

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.False(result.IsOk);
        Assert.Same(failure, result.Error.Value);
        Assert.Equal(typeof(TestFailure), result.Error.Type);
    }

    [Fact]
    public async Task Map_Should_ReturnAFaultedTask_When_TheLambdaThrows()
    {
        // arrange
        var failure = new InvalidOperationException("Operator failed.");
        var source = new TestStep<int>(static () => Flow.Ok(7));
        var step = source.Map<int, string>(_ => throw failure);

        // act
        var pending = TestExecutor
            .ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken)
            .AsTask();

        // assert
        Assert.True(pending.IsFaulted);
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => pending));
    }

    [Fact]
    public async Task Map_Should_SkipTheSource_When_TheTokenIsAlreadyCanceled()
    {
        // arrange
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var calls = 0;
        var source = new TestStep<int>(() =>
        {
            calls++;
            return Flow.Ok(7);
        });
        var step = source.Map<int, string>(static _ => throw new InvalidOperationException("Must not run."));

        // act
        var pending = TestExecutor.ExecuteAsync(step, cancellationToken: cancellation.Token).AsTask();

        // assert
        Assert.True(pending.IsCanceled);
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Then_Should_ReturnTheNewValue_When_TheSourceSucceeds()
    {
        // arrange
        var source = new TestStep<int>(static () => Flow.Ok(7));
        var step = source.Then(static value => new TestStep<string>(() => Flow.Ok(value.ToString())));

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal("7", result.Value);
    }

    [Fact]
    public async Task Then_Should_KeepTheFailure_When_TheSourceFails()
    {
        // arrange
        var failure = new TestFailure();
        var source = new TestStep<int>(() => Flow.Error(failure));
        var step = source.Then<int, string>(static _ => throw new InvalidOperationException("Must not run."));

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.False(result.IsOk);
        Assert.Same(failure, result.Error.Value);
        Assert.Equal(typeof(TestFailure), result.Error.Type);
    }

    [Fact]
    public async Task Then_Should_ReturnAFaultedTask_When_TheLambdaThrows()
    {
        // arrange
        var failure = new InvalidOperationException("Operator failed.");
        var source = new TestStep<int>(static () => Flow.Ok(7));
        var step = source.Then<int, string>(_ => throw failure);

        // act
        var pending = TestExecutor
            .ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken)
            .AsTask();

        // assert
        Assert.True(pending.IsFaulted);
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => pending));
    }

    [Fact]
    public async Task Then_Should_SkipTheSource_When_TheTokenIsAlreadyCanceled()
    {
        // arrange
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var calls = 0;
        var source = new TestStep<int>(() =>
        {
            calls++;
            return Flow.Ok(7);
        });
        var step = source.Then<int, string>(static _ => throw new InvalidOperationException("Must not run."));

        // act
        var pending = TestExecutor.ExecuteAsync(step, cancellationToken: cancellation.Token).AsTask();

        // assert
        Assert.True(pending.IsCanceled);
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Do_Should_KeepTheSourceValue_When_TheSourceSucceeds()
    {
        // arrange
        var source = new TestStep<int>(static () => Flow.Ok(7));
        var observed = 0;
        var step = source.Do(value => new TestStep<int>(() =>
        {
            observed = value;
            return Flow.Ok(42);
        }));

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(7, result.Value);
        Assert.Equal(7, observed);
    }

    [Fact]
    public async Task Do_Should_KeepTheFailure_When_TheSourceFails()
    {
        // arrange
        var failure = new TestFailure();
        var source = new TestStep<int>(() => Flow.Error(failure));
        var step = source.Do<int, string>(static _ => throw new InvalidOperationException("Must not run."));

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.False(result.IsOk);
        Assert.Same(failure, result.Error.Value);
        Assert.Equal(typeof(TestFailure), result.Error.Type);
    }

    [Fact]
    public async Task Do_Should_ReturnAFaultedTask_When_TheLambdaThrows()
    {
        // arrange
        var failure = new InvalidOperationException("Operator failed.");
        var source = new TestStep<int>(static () => Flow.Ok(7));
        var step = source.Do<int, string>(_ => throw failure);

        // act
        var pending = TestExecutor
            .ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken)
            .AsTask();

        // assert
        Assert.True(pending.IsFaulted);
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => pending));
    }

    [Fact]
    public async Task Do_Should_SkipTheSource_When_TheTokenIsAlreadyCanceled()
    {
        // arrange
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var calls = 0;
        var source = new TestStep<int>(() =>
        {
            calls++;
            return Flow.Ok(7);
        });
        var step = source.Do<int, string>(static _ => throw new InvalidOperationException("Must not run."));

        // act
        var pending = TestExecutor.ExecuteAsync(step, cancellationToken: cancellation.Token).AsTask();

        // assert
        Assert.True(pending.IsCanceled);
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData("Map", "MapStep`2")]
    [InlineData("Then", "ThenStep`3")]
    [InlineData("Do", "DoStep`3")]
    [InlineData("Finally", "FinallyStep`1")]
    [InlineData("Provide", "ProvideStep`2")]
    [InlineData("Provide cancellation", "ProvideCancellationStep`1")]
    [InlineData("Using dispose", "UsingStep`2", "DisposePlan")]
    [InlineData("Using release", "UsingStep`2", "ReleasePlan")]
    [InlineData("OrElse handler", "OrElseStep`1")]
    [InlineData("OrElse fallback", "OrElseStep`1")]
    [InlineData("MapError", "MapErrorStep`1")]
    public void Create_Should_ReuseThePlan_When_AnOperatorIsCalledTwice(
        string operation,
        string recordName,
        string planName = "Plan")
    {
        // arrange
        IStep<int> CreateStep(int input)
        {
            var source = new TestStep<int>(() => Ok(input));
            var failed = new TestStep<int>(() => Error(new TestFailure()));
            return operation switch
            {
                "Map" => source.Map(value => value + input),
                "Then" => source.Then(_ => Ok(input)),
                "Do" => source.Do(_ => Ok(input)),
                "Finally" => source.Finally(Ok()),
                "Provide" => Provide(source, input),
                "Provide cancellation" => Provide(source, CancellationToken.None, () => Error(new TestFailure())),
                "Using dispose" => Using(Ok(new MemoryStream()), _ => source),
                "Using release" => Using(Ok(input), _ => source, _ => Ok()),
                "OrElse handler" => failed.OrElse(_ => source),
                "OrElse fallback" => failed.OrElse(source),
                "MapError" => failed.MapError(_ => input),
                _ => throw new ArgumentOutOfRangeException(nameof(operation))
            };
        }

        // act
        var first = CreateStep(7);
        var second = CreateStep(8);

        // assert
        var type = first.GetType();
        Assert.Equal(recordName, type.Name);
        Assert.IsType(type, second);
        Assert.NotSame(first, second);
        Assert.Same(ReadPlan(first, planName), ReadPlan(second, planName));
    }

    [Theory]
    [InlineData("Map")]
    [InlineData("Then factory")]
    [InlineData("Do factory")]
    [InlineData("Then step")]
    [InlineData("ForEach factory")]
    [InlineData("ForEach unit factory")]
    public async Task ExecuteAsync_Should_HideFoamFrames_When_AnOperatorCallbackThrows(string operation)
    {
        // arrange
        var source = new TestStep<int>(static () => Flow.Ok(7));
        var step = operation switch
        {
            "Map" => source.Map(static _ => ThrowFromUserCode<int>()),
            "Then factory" => source.Then<int, int>(static _ => ThrowFromUserCode<IStep<int>>()),
            "Do factory" => source.Do<int, int>(static _ => ThrowFromUserCode<IStep<int>>()),
            "Then step" => source.Then(new TestStep<int>(ThrowFromUserCode<Result<int>>)),
            "ForEach factory" => ForEach(new[] { 1 }, static _ => ThrowFromUserCode<IStep<int>>()).Map(static _ => 0),
            "ForEach unit factory" => ForEach(new[] { 1 }, static _ => ThrowFromUserCode<IStep<Unit>>())
                .Map(static _ => 0),
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken)
        );

        // assert
        var trace = error.StackTrace!;
        Assert.Contains(nameof(ThrowFromUserCode), trace);
        Assert.Contains(nameof(ExecuteAsync_Should_HideFoamFrames_When_AnOperatorCallbackThrows), trace);
        Assert.DoesNotMatch(@"(?m)^\s+at Foam\.(?!Tests\.)", trace);
    }

    [Theory]
    [InlineData("Using dispose body factory", nameof(ThrowFromUserCode))]
    [InlineData("Using release body factory", nameof(ThrowFromUserCode))]
    [InlineData("Using release factory", nameof(ThrowFromUserCode))]
    [InlineData("Using release factory after suspension", nameof(ThrowFromUserCode))]
    [InlineData("Using dispose", nameof(ThrowingDisposable.Dispose))]
    [InlineData("Using async dispose", nameof(ThrowingAsyncDisposable.DisposeAsync))]
    [InlineData("Provide cancellation callback", nameof(ThrowFromUserCode))]
    [InlineData("Using body step", nameof(ThrowingStep<int>))]
    [InlineData("Using release step", nameof(ThrowingStep<Unit>))]
    [InlineData("Finally cleanup step", nameof(ThrowingStep<Unit>))]
    [InlineData("Provide child step", nameof(ThrowingStep<int>))]
    public async Task ExecuteAsync_Should_KeepOnlyUserFrames_When_AWrapperThrows(string operation, string userMethod)
    {
        // arrange
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        IStep<int> source = Ok(7);
        IStep<MemoryStream> acquire = Ok(new MemoryStream());
        var bodyGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var step = operation switch
        {
            "Using dispose body factory" => Using<MemoryStream, int>(
                acquire,
                static _ => ThrowFromUserCode<IStep<int>>()),
            "Using release body factory" => Using<int, int>(
                source,
                static _ => ThrowFromUserCode<IStep<int>>(),
                static _ => Ok()),
            "Using release factory" => Using(source, _ => source, static _ => ThrowFromUserCode<IStep<Unit>>()),
            "Using release factory after suspension" => Using(
                source,
                _ => new GatedStep(bodyGate.Task),
                static _ => ThrowFromUserCode<IStep<Unit>>()),
            "Using dispose" => Using(Ok(new ThrowingDisposable()), _ => source),
            "Using async dispose" => Using(Ok(new ThrowingAsyncDisposable()), _ => source),
            "Provide cancellation callback" => Provide(source, cancellation.Token, ThrowFromUserCode<Failure>),
            "Using body step" => Using(acquire, static _ => new ThrowingStep<int>()),
            "Using release step" => Using(source, _ => source, static _ => new ThrowingStep<Unit>()),
            "Finally cleanup step" => source.Finally(new ThrowingStep<Unit>()),
            "Provide child step" => Provide(new ThrowingStep<int>(), 1),
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };

        // act
        var pending = TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);
        if (operation == "Using release factory after suspension")
        {
            Assert.False(pending.IsCompleted);
        }

        bodyGate.SetResult();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await pending);

        // assert
        var trace = error.StackTrace!;
        Assert.Contains(userMethod, trace);
        Assert.Contains(nameof(ExecuteAsync_Should_KeepOnlyUserFrames_When_AWrapperThrows), trace);
        Assert.DoesNotMatch(@"(?m)^\s+at Foam\.(?!Tests\.)", trace);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static T ThrowFromUserCode<T>() => throw new InvalidOperationException("Operator callback failed.");

    private static object ReadPlan(IStep<int> step, string planName)
    {
        var stepType = step.GetType();
        var property = stepType.GetProperty(planName, BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(property);
        var planType = typeof(Plan<,>).MakeGenericType(stepType, typeof(int));
        var plan = property.GetValue(null);
        Assert.NotNull(plan);
        Assert.IsType(planType, plan);
        return plan;
    }

    private sealed record TestStep<T>(Func<Result<T>> Run) : IStep<T>
    {
        private static readonly Plan<TestStep<T>, T> s_plan = new(
            PlanNode.LeafAsync<TestStep<T>, T>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<T> IStep<T>.Plan => s_plan;

        private ValueTask<Result<T>> Execute(StepContext context) => new(Run());
    }

    private sealed record GatedStep(Task Gate) : IStep<int>
    {
        private static readonly Plan<GatedStep, int> s_plan = new(
            PlanNode.LeafAsync<GatedStep, int>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private async ValueTask<Result<int>> Execute(StepContext context)
        {
            await Gate;
            return Ok(7);
        }
    }

    private sealed record ThrowingStep<T> : IStep<T>
    {
        private static readonly Plan<ThrowingStep<T>, T> s_plan = new(
            PlanNode.LeafAsync<ThrowingStep<T>, T>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<T> IStep<T>.Plan => s_plan;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private ValueTask<Result<T>> Execute(StepContext context) => throw new InvalidOperationException();
    }

    private sealed class ThrowingDisposable : IDisposable
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Dispose() => throw new InvalidOperationException();
    }

    private sealed class ThrowingAsyncDisposable : IAsyncDisposable
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public ValueTask DisposeAsync() => throw new InvalidOperationException();
    }

    private sealed class TestFailure;
}
