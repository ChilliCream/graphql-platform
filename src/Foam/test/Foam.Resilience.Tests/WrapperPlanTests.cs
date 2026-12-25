using System.Runtime.CompilerServices;
using Foam.Testing;
using static Foam.Flow;
using static Foam.Resilience.Schedule;

namespace Foam.Resilience.Tests;

public sealed class WrapperPlanTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Retry_Should_LogEachChildVisit_When_TheScheduleRetries(bool callee)
    {
        // arrange
        var log = new InvokeCallLog();

        // act
        var result = callee
            ? await RunLogged(RetryWithVisibleCallee.Plan, new RetryWithVisibleCallee(), log)
            : await RunLogged(RetryWithVisibleChild.Plan, new RetryWithVisibleChild(), log);

        // assert
        Assert.Equal(3, log.Visits.Count);
        Assert.IsType<VisibleChildBusy>(result.Error.Value);
        if (callee)
        {
            Assert.True(VisibleChildCallee.Plan.Root.HasCompiledMethod);
            await CheckParity(RetryWithVisibleCallee.Plan, () => new RetryWithVisibleCallee(), 3);
        }
        else
        {
            await CheckParity(RetryWithVisibleChild.Plan, () => new RetryWithVisibleChild(), 3);
        }
    }

    [Fact]
    public void Retry_Should_LocateItsRootAtTheConstruction_When_TheLocationIsWrittenByHand()
    {
        // arrange
        var location = Assert.NotNull(Retry<int, string>.Plan.Root.Location);

        // act
        var line = File.ReadLines(RetrySource(location.Path)).ElementAt(location.Line - 1);

        // assert
        Assert.Equal(location.Column - 1, line.IndexOf("new(", StringComparison.Ordinal));
    }

    private static string RetrySource(string file, [CallerFilePath] string testFile = "")
        => Path.Combine(Path.GetDirectoryName(testFile)!, "../../src/Foam.Resilience/Retries", file);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Timeout_Should_LogOneChildVisit_When_TheChildReturnsAFailure(bool callee)
    {
        // arrange
        var log = new InvokeCallLog();

        // act
        var result = callee
            ? await RunLogged(TimeoutWithVisibleCallee.Plan, new TimeoutWithVisibleCallee(), log)
            : await RunLogged(TimeoutWithVisibleChild.Plan, new TimeoutWithVisibleChild(), log);

        // assert
        Assert.Single(log.Visits);
        Assert.IsType<VisibleChildBusy>(result.Error.Value);
        if (callee)
        {
            Assert.True(VisibleChildCallee.Plan.Root.HasCompiledMethod);
            await CheckParity(TimeoutWithVisibleCallee.Plan, () => new TimeoutWithVisibleCallee(), 1);
        }
        else
        {
            await CheckParity(TimeoutWithVisibleChild.Plan, () => new TimeoutWithVisibleChild(), 1);
        }
    }

    private static ValueTask<Result<int>> RunLogged<T>(Plan<T, int> plan, T request, InvokeCallLog log)
        where T : IStep<int>
        => StepRuntime.Default.ExecuteAsync(new Plan<T, int>(log.VisitAndConvert(plan.Root)), request, default);

    private static async Task CheckParity<TRoot>(Plan<TRoot, int> plan, Func<TRoot> create, int visits)
        where TRoot : IStep<int>
    {
        var runs = new List<List<string>>();
        var report = await PlanParity.CompareAsync(plan, () =>
        {
            var log = new WrapperCallLog();
            runs.Add(log.Events);
            return new(create(), StepRuntime.Default.CreateContext(log))
            {
                EventSnapshot = () => log.Events,
                ValueIdentity = error => ReferenceEquals(error, log.Failure) ? "visible child failure" : null
            };
        });
        Assert.True(report.HasCompiledRoot);
        report.EnsureEquivalent();
        Assert.All(runs, run => Assert.Equal(Enumerable.Repeat("child", visits), run));
    }

    private sealed class InvokeCallLog : PlanVisitor
    {
        private int _invokeDepth;

        public List<Type> Visits { get; } = [];

        protected override PlanNode VisitInvoke<TRoot, TResult>(InvokeNode<TRoot, TResult> node)
        {
            _invokeDepth++;
            try
            {
                return base.VisitInvoke(node);
            }
            finally
            {
                _invokeDepth--;
            }
        }

        protected override PlanNode VisitCall<TRoot, TStep, TResult>(
            CallNode<TRoot, TStep, TResult> node)
            => _invokeDepth > 0 && typeof(TStep) == typeof(VisibleChild)
                ? node.Update(PlanNode.CallAsync<TStep, LoggedChild<TStep, TResult>, TResult>(
                    (ref TStep step, Scope _) => new(step, Visits)))
                : base.VisitCall(node);
    }

    private sealed record LoggedChild<TStep, TResult>(TStep Child, List<Type> Visits) : IStep<TResult>
        where TStep : IStep<TResult>
    {
        private static readonly Plan<LoggedChild<TStep, TResult>, TResult> s_plan = new(
            PlanNode.LeafAsync<LoggedChild<TStep, TResult>, TResult>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<TResult> IStep<TResult>.Plan => s_plan;

        private ValueTask<Result<TResult>> Execute(StepContext context)
        {
            Visits.Add(typeof(TStep));
            return context.InvokeAsync(Child);
        }
    }
}

[Step]
internal sealed partial record RetryWithVisibleChild
{
    private IStep<int> Execute() => Steps.VisibleChild().Retry(On<VisibleChildBusy>(Recurs(2)));
}

[Step]
internal sealed partial record TimeoutWithVisibleChild
{
    private IStep<int> Execute() => Steps.VisibleChild().Timeout(TimeSpan.FromMinutes(1));
}

[Step]
internal sealed partial record RetryWithVisibleCallee
{
    private IStep<int> Execute() => Steps.VisibleChildCallee().Retry(On<VisibleChildBusy>(Recurs(2)));
}

[Step]
internal sealed partial record TimeoutWithVisibleCallee
{
    private IStep<int> Execute() => Steps.VisibleChildCallee().Timeout(TimeSpan.FromMinutes(1));
}

[Step]
internal sealed partial record VisibleChildCallee
{
    private IStep<int> Execute() => Steps.VisibleChild();
}

[Step]
internal readonly partial record struct VisibleChild
{
    private Result<int> Execute(StepContext context)
    {
        if (context.Services is WrapperCallLog log)
        {
            log.Events.Add("child");
            return Error(log.Failure);
        }

        return Error(new VisibleChildBusy());
    }
}

internal sealed record VisibleChildBusy;

internal sealed class WrapperCallLog : IServiceProvider
{
    public List<string> Events { get; } = [];

    public VisibleChildBusy Failure { get; } = new();

    public object? GetService(Type serviceType) => null;
}
