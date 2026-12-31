using Foam.Testing;
using static Foam.Flow;
using static Foam.Tests.SiteSweepExtensions;

namespace Foam.Tests;

public sealed class CompiledSiteCancellationTests
{
    [Theory]
    [InlineData("using")]
    [InlineData("async-using")]
    [InlineData("finally")]
    [InlineData("provide")]
    [InlineData("translate")]
    [InlineData("using-value")]
    [InlineData("finally-value")]
    [InlineData("provide-value")]
    [InlineData("nested-value")]
    [InlineData("loop-value")]
    [InlineData("recovery-value")]
    public async Task RunAsync_Should_MatchTheWalk_When_CancellationArrivesAtASiteBoundary(string site)
    {
        // arrange
        using var baseline = new SiteSweepProbe(-1);

        // act
        await (
            site switch
            {
                "using" => Sweep(SweptUsing.Plan, static p => new SweptUsing(p)),
                "async-using" => Sweep(SweptAsyncUsing.Plan, static p => new SweptAsyncUsing(p)),
                "finally" => Sweep(SweptFinally.Plan, static p => new SweptFinally(p)),
                "provide" => Sweep(SweptProvide.Plan, static p => new SweptProvide(p)),
                "translate" => Sweep(SweptTranslation.Plan, static p => new SweptTranslation(p)),
                "using-value" => Sweep(SweptUsingValue.Plan, static p => new SweptUsingValue(p)),
                "finally-value" => Sweep(SweptFinallyValue.Plan, static p => new SweptFinallyValue(p)),
                "provide-value" => Sweep(SweptProvideValue.Plan, static p => new SweptProvideValue(p)),
                "nested-value" => Sweep(SweptNestedValue.Plan, static p => new SweptNestedValue(p)),
                "loop-value" => Sweep(SweptLoopValue.Plan, static p => new SweptLoopValue(p)),
                _ => Sweep(SweptRecoveryValue.Plan, static p => new SweptRecoveryValue(p))
            });

        async Task Sweep<T>(Plan<T, int> plan, Func<SiteSweepProbe, T> create) where T : IStep<int>
        {
            await StepRuntime.Default.RunAsync(plan, create(baseline), default);
            for (var index = 0; index <= baseline.Events.Count; index++)
            {
                var report = await Compare(plan, index, create);

                // assert
                Assert.True(report.HasCompiledRoot);
                Assert.True(report.Differences.IsEmpty, $"{site} after {index} events: {string.Join("; ", report.Differences)}");
            }
        }
    }

    [Fact]
    public async Task RunAsync_Should_TranslateCancellation_When_TheBodyCancelsTheSuppliedToken()
    {
        // arrange
        using var probe = new SiteSweepProbe(2);

        // act
        var result = await TestExecutor.ExecuteAsync(
            new SweptTranslation(probe),
            cancellationToken: TestContext.Current.CancellationToken);
        var report = await Compare(SweptTranslation.Plan, 2, static p => new SweptTranslation(p));

        // assert
        AssertParity(report);
        Assert.Equal("elapsed", result.Error.Value);
        Assert.Equal(["build body", "body", "translate"], probe.Events);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunAsync_Should_CheckTheTokenOfTheCaller_When_TheBodyOfProvideEndsInAValue(bool compiled)
    {
        // arrange
        using var probe = new SiteSweepProbe(1);
        var plan = compiled ? SweptProvideValue.Plan : SweptProvideValue.Plan.RewriteWithoutCompiledMethods();
        var context = StepRuntime.Default.CreateContext(cancellationToken: probe.Token);

        // act
        var canceled = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            StepRuntime.Default.RunAsync(plan, new SweptProvideValue(probe), context).AsTask()
        );

        // assert
        Assert.Equal(probe.Token, canceled.CancellationToken);
        Assert.Equal(["body"], probe.Events);
    }

    private static async Task<PlanParityReport> Compare<T>(Plan<T, int> plan, int index, Func<SiteSweepProbe, T> create) where T : IStep<int>
    {
        using var compiled = new SiteSweepProbe(index);
        using var walked = new SiteSweepProbe(index);
        var probes = new Queue<SiteSweepProbe>([compiled, walked]);
        return await PlanParity.CompareAsync(plan, () =>
        {
            var probe = probes.Dequeue();
            var context = typeof(T) == typeof(SweptTranslation)
                ? default
                : StepRuntime.Default.CreateContext(cancellationToken: probe.Token);
            return new PlanExecutionProbe<T>(create(probe), context)
            {
                EventSnapshot = () => probe.Events,
                ExceptionIdentity = static exception => exception.Message
            };
        });
    }

    private static void AssertParity(PlanParityReport report)
    {
        Assert.True(report.HasCompiledRoot);
        report.EnsureEquivalent();
    }
}

[Step]
internal sealed partial record SweptUsing(SiteSweepProbe Probe)
{
    private IStep<int> Execute() => Using(SweepValue(Probe, Probe.Build("acquire")), _ => SweepValue(Probe, Probe.Build("body")),
        _ => SweepCleanup(Probe, Probe.Build("release"))).Then(_ => SweepValue(Probe, Probe.Build("after")));
}

[Step]
internal sealed partial record SweptAsyncUsing(SiteSweepProbe Probe)
{
    private IStep<int> Execute() => Using(SweepValue(Probe, Probe.Build("acquire")), _ => SweepAsyncValue(Probe, Probe.Build("body")),
        _ => SweepCleanup(Probe, Probe.Build("release"))).Then(_ => SweepValue(Probe, Probe.Build("after")));
}

[Step]
internal sealed partial record SweptFinally(SiteSweepProbe Probe)
{
    private IStep<int> Execute() => SweepValue(Probe, Probe.Build("body")).Finally(SweepCleanup(Probe, Probe.Build("release")))
        .Then(_ => SweepValue(Probe, Probe.Build("after")));
}

[Step]
internal sealed partial record SweptProvide(SiteSweepProbe Probe)
{
    private IStep<int> Execute() => Provide(SweepValue(Probe, Probe.Build("body")), Probe.Resource())
        .Then(_ => SweepValue(Probe, Probe.Build("after")));
}

[Step]
internal sealed partial record SweptTranslation(SiteSweepProbe Probe)
{
    private IStep<int> Execute()
        => Provide(
                SweepValue(Probe, Probe.Build("body")).Then(_ => SweepValue(Probe, Probe.Build("next"))),
                Probe.Token,
                () => Error(Probe.Translate()))
            .Then(_ => SweepValue(Probe, Probe.Build("after")));
}

// The last operation of each part below only reads a value, so its cancellation check is the last statement of the part.
[Step]
internal sealed partial record SweptUsingValue(SiteSweepProbe Probe)
{
    private IStep<int> Execute()
        => Using(
                SweepValue(Probe, "acquire"),
                _ => SweepCleanup(Probe, "body").Then(_ => Ok()),
                _ => SweepCleanup(Probe, "release").Then(_ => Ok()))
            .Then(_ => Ok(Probe.Visit("after")));
}

[Step]
internal sealed partial record SweptFinallyValue(SiteSweepProbe Probe)
{
    private IStep<int> Execute()
        => SweepCleanup(Probe, "body")
            .Then(_ => Ok())
            .Finally(SweepCleanup(Probe, "release").Then(_ => Ok()))
            .Then(_ => Ok(Probe.Visit("after")));
}

[Step]
internal sealed partial record SweptProvideValue(SiteSweepProbe Probe)
{
    private IStep<int> Execute()
        => Provide(SweepCleanup(Probe, "body").Then(_ => Ok()), CancellationToken.None)
            .Then(_ => Ok(Probe.Visit("after")));
}

[Step]
internal sealed partial record SweptNestedValue(SiteSweepProbe Probe)
{
    private IStep<int> Execute()
        => Provide(Provide(SweepCleanup(Probe, "body").Then(_ => Ok()), "scope"), CancellationToken.None)
            .Then(_ => Ok(Probe.Visit("after")));
}

[Step]
internal sealed partial record SweptLoopValue(SiteSweepProbe Probe)
{
    private IStep<int> Execute()
        => ForEach(
                new[] { 1, 2 },
                _ =>
                    Provide(SweepCleanup(Probe, "body").Then(_ => Ok()), CancellationToken.None)
                        .Then(_ => Ok(Probe.Visit("item"))))
            .Then(_ => Ok(Probe.Visit("after")));
}

[Step]
internal sealed partial record SweptRecoveryValue(SiteSweepProbe Probe)
{
    private IStep<int> Execute()
        => SweepDecline(Probe, "body")
            .OrElse(error =>
                error switch
                {
                    Declined => Provide(SweepCleanup(Probe, "recovery").Then(_ => Ok()), CancellationToken.None),
                    _ => error
                }
            )
            .Then(_ => Ok(Probe.Visit("after")));

    internal sealed record Declined;
}

internal static partial class SiteSweep
{
    [Step]
    internal sealed partial record SweepDecline(SiteSweepProbe Probe, string Event)
    {
        private Result<Unit> Execute()
        {
            Probe.Visit(Event);
            return Error(new SweptRecoveryValue.Declined());
        }
    }

    [Step]
    internal sealed partial record SweepValue(SiteSweepProbe Probe, string Event)
    {
        private int Execute() => Probe.Visit(Event);
    }

    [Step]
    internal sealed partial record SweepAsyncValue(SiteSweepProbe Probe, string Event)
    {
        private ValueTask<int> Execute() => new(Probe.Visit(Event));
    }

    [Step]
    internal sealed partial record SweepCleanup(SiteSweepProbe Probe, string Event)
    {
        private void Execute() => Probe.Visit(Event);
    }
}

internal sealed class SiteSweepProbe(int cancelAfter) : IDisposable
{
    private readonly CancellationTokenSource _source = new();

    public List<string> Events { get; } = [];

    public CancellationToken Token
    {
        get
        {
            if (cancelAfter == 0)
            {
                _source.Cancel();
            }
            return _source.Token;
        }
    }

    public string Build(string name)
    {
        Visit($"build {name}");
        return name;
    }

    public int Visit(string name)
    {
        Events.Add(name);
        if (Events.Count == cancelAfter)
        {
            _source.Cancel();
        }
        return 42;
    }

    public string Resource()
    {
        Visit("resource");
        return "scope";
    }

    public string Translate()
    {
        Visit("translate");
        return "elapsed";
    }

    public void Dispose() => _source.Dispose();
}
