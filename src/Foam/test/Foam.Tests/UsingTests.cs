using System.Reflection;
using static Foam.Flow;

namespace Foam.Tests;

public class UsingTests
{
    [Fact]
    public async Task Using_Should_DisposeEachResourceOnce_When_ThePlanRunsTwice()
    {
        // arrange
        var events = new List<string>();
        var plan = Using(
            new Acquire(() => new Lease(events)),
            lease =>
            {
                events.Add("body");
                return Ok(42);
            });
        Assert.Empty(events);

        // act
        var first = await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);
        var second = await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(42, first.Value);
        Assert.Equal(42, second.Value);
        Assert.Equal(["body", "dispose", "body", "dispose"], events);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Using_Should_ReuseThePlan_When_CalledTwice(bool explicitRelease)
    {
        // arrange
        var firstEvents = new List<string>();
        var secondEvents = new List<string>();
        var firstLease = new Lease(firstEvents);
        var secondLease = new Lease(secondEvents);
        var first = CreateStep(firstLease, 1, firstEvents, explicitRelease);
        var second = CreateStep(secondLease, 2, secondEvents, explicitRelease);
        const BindingFlags planFlags = BindingFlags.Static | BindingFlags.Public;
        var stepType = first.GetType();
        var disposePlan = stepType.GetProperty("DisposePlan", planFlags)!;
        var releasePlan = stepType.GetProperty("ReleasePlan", planFlags)!;

        // act
        var firstResult = await TestExecutor.ExecuteAsync(
            first,
            cancellationToken: TestContext.Current.CancellationToken);
        var secondResult = await TestExecutor.ExecuteAsync(
            second,
            cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.NotSame(disposePlan.GetValue(null), releasePlan.GetValue(null));
        Assert.Equal(1, firstResult.Value);
        Assert.Equal(2, secondResult.Value);
        Assert.Equal(["body", explicitRelease ? "release" : "dispose"], firstEvents);
        Assert.Equal(["body", explicitRelease ? "release" : "dispose"], secondEvents);

        static IStep<int> CreateStep(Lease lease, int value, List<string> events, bool explicitRelease)
        {
            IStep<int> Body(Lease acquired)
            {
                Assert.Same(lease, acquired);

                events.Add("body");
                return Ok(value);
            }

            IStep<Unit> Release(Lease acquired)
            {
                Assert.Same(lease, acquired);

                events.Add("release");
                return Ok();
            }

            return explicitRelease ? Using(Ok(lease), Body, Release) : Using(Ok(lease), Body);
        }
    }

    [Fact]
    public async Task Using_Should_SkipBodyAndRelease_When_AcquisitionFails()
    {
        // arrange
        var failure = new Busy();
        Result<Lease> acquire = Error(failure);
        var plan =
            Using<Lease, int>(
                acquire,
                _ => throw new InvalidOperationException(),
                _ => throw new InvalidOperationException());

        // act
        var result = await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Same(failure, result.Error.Value);
    }

    [Fact]
    public async Task Using_Should_Dispose_When_BuildingTheBodyThrows()
    {
        // arrange
        var events = new List<string>();
        var plan = Using<Lease, int>(Ok(new Lease(events)), _ => throw new FormatException());

        // act
        await Assert.ThrowsAsync<FormatException>(() =>
            TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken).AsTask()
        );

        // assert
        Assert.Equal(["dispose"], events);
    }

    [Fact]
    public async Task Using_Should_Dispose_When_CancellationArrivesDuringAcquisition()
    {
        // arrange
        using var cancellation = new CancellationTokenSource();
        var events = new List<string>();
        var acquire = new Acquire(() =>
        {
            cancellation.Cancel();
            return new Lease(events);
        });
        var plan = Using<Lease, int>(acquire, _ => throw new InvalidOperationException());

        // act
        var exception = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            TestExecutor.ExecuteAsync(plan, cancellationToken: cancellation.Token).AsTask()
        );

        // assert
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.Equal(["dispose"], events);
    }

    [Fact]
    public async Task Using_Should_AwaitOnlyAsyncDisposal_When_BothInterfacesAreAvailable()
    {
        // arrange
        var lease = new AsyncLease();
        var failure = new Busy();
        var plan = Using(Ok(lease), _ => (Result<int>)Error(failure));

        // act
        var pending = TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(pending.IsCompleted);
        lease.Release.SetResult();
        var result = await pending;

        // assert
        Assert.Same(failure, result.Error.Value);
        Assert.Equal(1, lease.AsyncDisposals);
        Assert.Equal(0, lease.SyncDisposals);
    }

    [Fact]
    public async Task Using_Should_RunOnlyExplicitRelease_When_ResourceAlsoImplementsDisposable()
    {
        // arrange
        var events = new List<string>();
        var plan = Using(
            Ok(new Lease(events)),
            _ => Ok(7),
            _ =>
            {
                events.Add("release");
                return Ok();
            });

        // act
        var result = await TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(7, result.Value);
        Assert.Equal(["release"], events);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Using_Should_PreserveTheBodyProblem_When_DisposalAlsoThrows(bool throws)
    {
        // arrange
        var fault = new FormatException();
        var failure = new Busy();
        var plan = Using(Ok(new BrokenLease()), _ => throws ? throw fault : (Result<int>)Error(failure));

        // act
        var exception = await Assert.ThrowsAsync<CleanupException>(() =>
            TestExecutor.ExecuteAsync(plan, cancellationToken: TestContext.Current.CancellationToken).AsTask()
        );

        // assert
        Assert.IsType<IOException>(exception.InnerException);
        Assert.Same(throws ? fault : null, exception.BodyException);
        Assert.Same(throws ? null : failure, exception.BodyFailure?.Value);
    }

    [Fact]
    public void Using_Should_RejectMissingCleanup_When_BuildingAStandalonePlan()
    {
        // arrange
        var acquire = Ok(1);

        // act
        var error = Assert.Throws<ArgumentException>(() => Using(acquire, id => Ok(id)));

        // assert
        Assert.Equal("FOAM912", error.Data["foam.code"]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Using_Should_ReportADeclaredReleaseFailure_When_TheBodyCompletes(bool suspends, bool bodyFails)
    {
        // arrange
        var bodyFailure = Error(new Busy());
        var releaseFailure = Error(17);
        var acquire = PlanNode.Ok<Unit, int>(static (ref _, _) => 42);
        var resource = PlanNode.Parameter<int>("resource");
        var body = bodyFails
            ? (PlanNode<Unit, int>)PlanNode.Fail<Unit, int>((ref _, _) => bodyFailure)
            : PlanNode.Ok<Unit, int>((ref _, scope) => scope.Get(resource));
        var release = suspends
            ? (PlanNode<Unit, Unit>)
                PlanNode.CallAsync<Unit, AsyncFailedRelease, Unit>((ref _, _) => new(releaseFailure))
            : PlanNode.Fail<Unit, Unit>((ref _, _) => releaseFailure);
        var plan = PlanNode.Using(acquire, PlanNode.Lambda(resource, body), PlanNode.Lambda(resource, release));

        // act
        var error = await Record.ExceptionAsync(async () => { await PlanNode.RunAsync(plan, default(Unit)); });

        // assert
        if (bodyFails)
        {
            var combined = Assert.IsType<CleanupException>(error);
            Assert.Null(combined.BodyException);
            Assert.Equal(bodyFailure, combined.BodyFailure);
            error = combined.InnerException;
        }

        var invalidRelease = Assert.IsType<InvalidOperationException>(error);
        Assert.Contains("type 'int'", invalidRelease.Message);
    }

    private sealed class AsyncFailedRelease(Failure failure) : IStep<Unit>
    {
        private static readonly Plan<AsyncFailedRelease, Unit> s_plan = new(
            PlanNode.LeafAsync<AsyncFailedRelease, Unit>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<Unit> IStep<Unit>.Plan => s_plan;

        private async ValueTask<Result<Unit>> Execute(StepContext context)
        {
            await Task.Yield();
            return failure;
        }
    }

    private sealed record Busy;

    private sealed class Lease(List<string> events) : IDisposable
    {
        public void Dispose() => events.Add("dispose");
    }

    private sealed class Acquire(Func<Lease> acquire) : IStep<Lease>
    {
        private static readonly Plan<Acquire, Lease> s_plan = new(
            PlanNode.LeafAsync<Acquire, Lease>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<Lease> IStep<Lease>.Plan => s_plan;

        private ValueTask<Result<Lease>> Execute(StepContext context) => new(Ok(acquire()));
    }

    private sealed class AsyncLease : IDisposable, IAsyncDisposable
    {
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int AsyncDisposals { get; private set; }

        public int SyncDisposals { get; private set; }

        public void Dispose() => SyncDisposals++;

        public ValueTask DisposeAsync()
        {
            AsyncDisposals++;
            return new(Release.Task);
        }
    }

    private sealed class BrokenLease : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.FromException(new IOException());
    }
}
