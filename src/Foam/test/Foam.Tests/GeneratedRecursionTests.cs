using Foam.Resilience;
using Microsoft.Extensions.DependencyInjection;
using static Foam.Flow;

namespace Foam.Tests.GeneratedRecursion;

public sealed class GeneratedRecursionTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(5, false)]
    [InlineData(6, true)]
    [InlineData(7, true)]
    public async Task RunAsync_Should_AgreeWithTheNodeWalk_When_ACompositionRecurses(int depth, bool reject)
    {
        // arrange
        Result<int> expected = reject ? Error(new Rejected()) : Ok(17);

        // act and assert
        await AssertParity(Self.Plan, new Self(depth, reject), expected);
        await AssertParity(Left.Plan, new Left(depth, reject), expected);
        await AssertParity(Right.Plan, new Right(depth, reject), expected);
        await AssertParity(Outside.Plan, new Outside(depth, reject), expected);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(9)]
    public async Task Rewrite_Should_KeepTheOriginalValue_When_TheGeneratedPlanHasCycles(int depth)
    {
        // arrange, act and assert for self, mutual and interlocking cycles
        await CheckRewrites(Self.Plan, new Self(depth, false), RecursionLeaf<Self>());
        // At odd depth the last call is in Right, not Left.
        await CheckRewrites(
            Left.Plan,
            new Left(depth, false),
            depth % 2 == 0 ? RecursionLeaf<Left>() : RecursionLeaf<Right>());
        await CheckRewrites(Entry.Plan, new Entry(depth), RecursionLeaf<Reader>());
    }

    [Fact]
    public async Task RunAsync_Should_RetryARecursiveChild_When_ItsFirstAttemptFails()
    {
        // arrange
        var service = new Attempts();
        var services = new RegisteredAttempts(service);
        var context = StepRuntime.Default.CreateContext(services, TestContext.Current.CancellationToken);
        var validation = Retried.Plan.Validate(services);
        Assert.True(validation.IsAvailable);
        validation.ThrowIfInvalid();
        Assert.Empty(validation.MissingServices);
        Assert.Empty(validation.UncheckedSteps);

        // act
        var compiled = await StepRuntime.Default.ExecuteAsync(Retried.Plan, new Retried(3), context);
        Assert.Equal(2, service.Count);
        service.Count = 0;
        var walked = await StepRuntime.Default.ExecuteAsync(
            Retried.Plan.RewriteWithoutCompiledMethods(),
            new Retried(3),
            context);

        // assert
        Assert.Equal(2, service.Count);
        Assert.Equal(42, compiled.Value);
        Assert.Equal(compiled.Value, walked.Value);
    }

    [Fact]
    public async Task RunAsync_Should_RunAClosedErrorSwitch_When_TheErrorComesFromARecursivePeer()
    {
        // arrange
        var step = new Handle(11);

        // act and assert
        await AssertParity(Handle.Plan, step, Ok(23));
    }

    [Fact]
    public async Task RunAsync_Should_ThrowFOAM927_When_CompiledDescentExhaustsASmallStack()
    {
        // arrange
        var plan = Dive.Plan;
        Assert.True(plan.Root.HasCompiledMethod);
        var completion = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                StepRuntime.Default.ExecuteAsync(plan, new Dive(false), default).AsTask().GetAwaiter().GetResult();
                completion.SetResult(null);
            }
            catch (Exception error)
            {
                completion.SetResult(error);
            }
        }, 512 * 1024)
        { IsBackground = true };

        // act
        thread.Start();
        var failure = await completion.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal("FOAM927", Assert.IsType<InvalidOperationException>(failure).Data["foam.code"]);
    }

    [Fact]
    public async Task RunAsync_Should_RestoreTheCallerAmbient_When_TheRecursiveCompiledMethodReturns()
    {
        // arrange
        var value = new AsyncLocal<int> { Value = 2 };
        var input = new Ambient(4, value);
        Assert.True(Ambient.Plan.Root.HasCompiledMethod);

        // act
        var result = await StepRuntime.Default.ExecuteAsync(Ambient.Plan, input, default);

        // assert
        Assert.Equal(9, result.Value);
        Assert.Equal(2, value.Value);
    }

    [Fact]
    public async Task RunAsync_Should_ReturnTheWrapperError_When_ItFailsBeforeItsRecursiveChild()
    {
        // arrange: guard X11, which already returned the wrapper failure before this change.
        var step = new BeforeChildSpin(0);

        // act and assert
        await AssertParity(BeforeChildSpin.Plan, step, Error(new Rejected()));
    }

    [Fact]
    public async Task RunAsync_Should_UseTheBody_When_RecursiveAcquisitionSucceeds()
    {
        // Guard the terminating members of Y10U and Y18 in both execution forms.
        await AssertParity(AcquireThroughWrapper.Plan, new AcquireThroughWrapper(1), Error(new Rejected()));
        await AssertParity(AcquireDirectly.Plan, new AcquireDirectly(1), Ok(3));
    }

    [Fact]
    public async Task RunAsync_Should_ReturnTheOutcome_When_ARecursiveFinalizerReturns()
    {
        // Baseline guards: the terminating controls from Z01, Z02 and Z04.
        await AssertParity(ReleaseSelf.Plan, new ReleaseSelf(3), Ok());
        await AssertParity(FinallyBody.Plan, new FinallyBody(1), Ok());
        await AssertParity(FinallyBody.Plan, new FinallyBody(0), Error(new Rejected()));
        await AssertParity(FinallyCleanup.Plan, new FinallyCleanup(2), Ok());
        await AssertParity(UsingBody.Plan, new UsingBody(2), Ok());
        await AssertParity(UsingBody.Plan, new UsingBody(0), Error(new Rejected()));
        await AssertParity(UsingRelease.Plan, new UsingRelease(2), Ok());
    }

    private static async Task AssertParity<T, TResult>(Plan<T, TResult> plan, T step, Result<TResult> expected)
        where T : IStep<TResult>
    {
        Assert.True(plan.Root.HasCompiledMethod);
        Assert.False(plan.Root.IsSynchronous);
        var compiled = await StepRuntime.Default.ExecuteAsync(plan, step, default);
        var walked = await StepRuntime.Default.ExecuteAsync(plan.RewriteWithoutCompiledMethods(), step, default);
        Assert.Equal(expected.IsOk, compiled.IsOk);
        Assert.Equal(expected.IsOk, walked.IsOk);
        if (expected.IsOk)
        {
            Assert.Equal(expected.Value, compiled.Value);
            Assert.Equal(expected.Value, walked.Value);
        }
        else
        {
            Assert.Equal(expected.Error.Type, compiled.Error.Type);
            Assert.Equal(expected.Error.Type, walked.Error.Type);
        }
    }

    private static async Task CheckRewrites<T>(Plan<T, int> plan, T step, PlanNode leaf) where T : IStep<int>
    {
        var original = await StepRuntime.Default.ExecuteAsync(plan, step, default);
        Assert.Equal(17, original.Value);
        await Check(plan.Replace(leaf, MakeReplacement(leaf, original.Value)), original.Value);
        await Check(plan.Replace(leaf, MakeReplacement(leaf, 100)), 100);
        var visitor = new RebuildCallsVisitor();
        await Check(plan.Rewrite(visitor), original.Value);
        Assert.True(visitor.Steps.Count > 1);
        await Check(plan.RewriteWithoutCompiledMethods(), original.Value);

        async Task Check(Plan<T, int> rewritten, int expected)
        {
            var result = await StepRuntime.Default.ExecuteAsync(rewritten, step, default);
            Assert.Equal(expected, result.Value);
        }
    }

    private static PlanNode MakeReplacement(PlanNode leaf, int value)
        => leaf switch
        {
            PlanNode<Self, int> => PlanNode.Ok<Self, int>(value),
            PlanNode<Left, int> => PlanNode.Ok<Left, int>(value),
            PlanNode<Right, int> => PlanNode.Ok<Right, int>(value),
            PlanNode<Reader, int> => PlanNode.Ok<Reader, int>(value),
            _ => throw new ArgumentException(nameof(leaf))
        };

    private static PlanNode RecursionLeaf<T>() where T : IStep<int>
    {
        var root =
            typeof(T) == typeof(Self) ? (PlanNode)Self.Plan.Root
            : typeof(T) == typeof(Left) ? Left.Plan.Root
            : typeof(T) == typeof(Right) ? Right.Plan.Root : Reader.Plan.Root;
        var search = new FindLeaf();
        search.Visit(root);
        return Assert.IsType<PlanNode<T, int>>(search.Leaf, exactMatch: false);
    }

    private sealed class RegisteredAttempts(Attempts service) : IServiceProvider, IServiceProviderIsService
    {
        public bool IsService(Type serviceType) => serviceType == typeof(Attempts);

        public object? GetService(Type serviceType)
            => IsService(serviceType) ? service
            : serviceType == typeof(IServiceProviderIsService) ? this : null;
    }

    private sealed class FindLeaf : PlanVisitor
    {
        public PlanNode? Leaf { get; private set; }

        protected override PlanNode VisitCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
        {
            if (typeof(TStep) == typeof(Leaves.End))
            {
                Leaf ??= node;
            }
            return node;
        }
    }
}

internal sealed record Rejected;

internal static partial class Leaves
{
    [Step]
    internal sealed partial record End(bool Reject)
    {
        private Result<int> Execute() => Reject ? Error(new Rejected()) : Ok(17);
    }
}

[Step]
internal sealed partial record Self(int Depth, bool Reject)
{
    private IStep<int> Execute() => Depth == 0 ? Leaves.End(Reject) : new Self(Depth - 1, Reject);
}

[Step]
internal sealed partial record Left(int Depth, bool Reject)
{
    private IStep<int> Execute() => Depth == 0 ? Leaves.End(Reject) : new Right(Depth - 1, Reject);
}

[Step]
internal sealed partial record Right(int Depth, bool Reject)
{
    private IStep<int> Execute() => Depth == 0 ? Leaves.End(Reject) : new Left(Depth - 1, Reject);
}

[Step]
internal sealed partial record Outside(int Depth, bool Reject)
{
    private IStep<int> Execute() => new Left(Depth, Reject);
}

[Step]
internal sealed partial record Entry(int Depth)
{
    private IStep<int> Execute() => new Reader(Depth);
}

[Step]
internal sealed partial record First(int Depth)
{
    private IStep<int> Execute() => new Second(Depth - 1);
}

[Step]
internal sealed partial record Second(int Depth)
{
    private IStep<int> Execute() => new Reader(Depth - 1);
}

[Step]
internal sealed partial record Reader(int Depth)
{
    private IStep<int> Execute()
        => Depth <= 0 ? Leaves.End(false)
        : Depth % 2 == 0 ? new First(Depth - 1) : new Second(Depth - 1);
}

internal sealed class Attempts
{
    public int Count { get; set; }
}

internal static partial class Leaves
{
    [Step]
    internal sealed partial record TryEnd
    {
        private Result<int> Execute(Attempts attempts) => ++attempts.Count == 1 ? Error(new Rejected()) : Ok(42);
    }
}

[Step]
internal sealed partial record Retried(int Depth)
{
    private IStep<int> Execute()
        => Depth == 0 ? Leaves.TryEnd() : new Retried(Depth - 1).Retry(Schedule.On<Rejected>(Schedule.Recurs(1)));
}

internal static partial class Leaves
{
    [Step]
    internal sealed partial record RejectEnd
    {
        private Result<int> Execute() => Error(new Rejected());
    }
}

[Step]
internal sealed partial record Handle(int Depth)
{
    private IStep<int> Execute()
        => new HandlePeer(Depth).OrElse(error =>
            error switch
            {
                Rejected => Ok(23),
                _ => error
            }
        );
}

[Step]
internal sealed partial record HandlePeer(int Depth)
{
    private IStep<int> Execute() => Depth == 0 ? Leaves.RejectEnd() : new Handle(Depth - 1);
}

[Step]
internal sealed partial record Dive(bool Stop)
{
    private IStep<int> Execute() => Stop ? Ok(0) : new Dive(false);
}

[Step]
internal sealed partial record Ambient(int Depth, AsyncLocal<int> Value)
{
    private IStep<int> Execute() => Depth == 0 ? Leaves.SetAmbient(Value) : new Ambient(Depth - 1, Value);
}

internal static partial class Leaves
{
    [Step]
    internal sealed partial record SetAmbient(AsyncLocal<int> Value)
    {
        private int Execute() => Value.Value = 9;
    }

    [Step]
    internal sealed partial record BeforeChildCheck(int Depth)
    {
        private Result<int> Execute() => Depth > 3 ? Error(new Rejected()) : Ok(Depth);
    }

    [Step]
    internal sealed partial record BeforeChildWrapper(IStep<int> Child, int Depth)
    {
        private IStep<int> Execute() => Leaves.BeforeChildCheck(Depth).Then(_ => Child);
    }
}

[Step]
internal sealed partial record BeforeChildSpin(int Depth)
{
    private IStep<int> Execute() => Leaves.BeforeChildWrapper(new BeforeChildSpin(Depth + 1), Depth);
}

internal static partial class Leaves
{
    [Step]
    internal sealed partial record AcquireValue(int Value)
    {
        private int Execute() => Value;
    }

    [Step]
    internal sealed partial record ReleaseValue(int Value)
    {
        private Unit Execute() => default;
    }

    [Step]
    internal sealed partial record AcquireWrapper(IStep<int> Child)
    {
        private IStep<int> Execute()
            => Using(Child, v => v >= 0 ? Ok(v) : Error(new Rejected()), v => Leaves.ReleaseValue(v));
    }
}

[Step]
internal sealed partial record AcquireThroughWrapper(int Depth)
{
    private IStep<int> Execute()
        => Depth == 0 ? Leaves.AcquireValue(-1) : Leaves.AcquireWrapper(new AcquireThroughWrapper(Depth - 1));
}

[Step]
internal sealed partial record AcquireDirectly(int Depth)
{
    private IStep<int> Execute()
        => Depth == 0
            ? Leaves.AcquireValue(3)
            : Using(new AcquireDirectly(Depth - 1), v => Ok(v), v => Leaves.ReleaseValue(v));
}

internal static partial class Leaves
{
    [Step]
    internal sealed partial record FinalizedWork(int Value)
    {
        private Result<Unit> Execute() => Value > 0 ? Ok() : Error(new Rejected());
    }
}

[Step]
internal sealed partial record ReleaseSelf(int Depth)
{
    private IStep<Unit> Execute()
        => Depth <= 0 ? Ok() : Using(Leaves.AcquireValue(Depth), _ => Ok(), v => Steps.ReleaseSelf(v - 1));
}

[Step]
internal sealed partial record FinallyBody(int Depth)
{
    private IStep<Unit> Execute() => Leaves.FinalizedWork(Depth).Finally(new FinallyCleanup(Depth - 1));
}

[Step]
internal sealed partial record FinallyCleanup(int Depth)
{
    private IStep<Unit> Execute()
        => Depth <= 0
            ? Ok()
            : new FinallyBody(Depth).OrElse(error =>
                error switch
                {
                    Rejected => Ok(),
                    _ => error
                }
            );
}

[Step]
internal sealed partial record UsingBody(int Depth)
{
    private IStep<Unit> Execute()
        => Using(Leaves.AcquireValue(Depth), v => Leaves.FinalizedWork(v), v => new UsingRelease(v - 1));
}

[Step]
internal sealed partial record UsingRelease(int Depth)
{
    private IStep<Unit> Execute()
        => Depth <= 0
            ? Ok()
            : new UsingBody(Depth).OrElse(error =>
                error switch
                {
                    Rejected => Ok(),
                    _ => error
                }
            );
}
