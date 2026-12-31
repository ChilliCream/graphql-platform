using System.Runtime.CompilerServices;
using Foam.Testing;
using static Foam.Flow;

namespace Foam.Tests;

public sealed class CompiledResourceTests
{
    [Theory]
    [InlineData("ok")]
    [InlineData("body-fail")]
    [InlineData("body-throw")]
    [InlineData("release-throw")]
    [InlineData("both-throw")]
    [InlineData("cancel-in-release")]
    public async Task RunAsync_Should_MatchTheWalk_When_AUsingSiteIsInsideFinally(string outcome)
    {
        // arrange
        var plan = SitedWork.Plan;
        using var compiled = new SiteProbe(outcome);
        using var walked = new SiteProbe(outcome);
        var probes = new[] { compiled, walked };
        int next = 0;

        // act
        var report = await PlanParity.CompareAsync(plan, () => Probe(probes[next++]));

        // assert
        Assert.True(report.HasCompiledRoot);
        report.EnsureEquivalent();
        Assert.Equal(["body:42", "release:7:False", "outer:7:False"], compiled.Events);
        await AssertOutcomeAsync(plan, outcome);
    }

    [Theory]
    [InlineData("ok")]
    [InlineData("body-fail")]
    [InlineData("both-throw")]
    [InlineData("cancel-in-release")]
    public async Task RunAsync_Should_MatchTheWalk_When_TheBodyIsSuspended(string outcome)
    {
        // arrange
        using var compiled = new SiteProbe(outcome);
        using var walked = new SiteProbe(outcome);
        var probes = new[] { compiled, walked };
        int next = 0;

        // act
        var report = await PlanParity.CompareAsync(AsyncSitedWork.Plan, () =>
        {
            var probe = probes[next++];
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return new PlanExecutionProbe<AsyncSitedWork>(new(probe, gate.Task), probe.Context)
            {
                EventSnapshot = () => probe.Events,
                ExceptionIdentity = Identify,
                TaskDriver = pending =>
                {
                    Assert.False(pending.IsCompleted);
                    gate.SetResult();
                }
            };
        });

        // assert
        Assert.True(report.HasCompiledRoot);
        report.EnsureEquivalent();
        Assert.Equal(["body:42", "release:7:False", "outer:7:False"], compiled.Events);
    }

    [Fact]
    public async Task Run_Should_ReportTheSite_When_ProvideGetsANullResource()
    {
        // arrange
        var plan = NullSitedResource.Plan;
        Assert.True(plan.Root.HasCompiledMethod);
        var walked = plan.WithoutCompiledMethods();

        // act
        var active = await Assert.ThrowsAsync<ArgumentNullException>(() =>
            StepRuntime.Default.RunAsync(plan, new NullSitedResource(), default).AsTask()
        );
        var stripped = await Assert.ThrowsAsync<ArgumentNullException>(() =>
            StepRuntime.Default.RunAsync(walked, new NullSitedResource(), default).AsTask()
        );

        // assert
        Assert.Equal("FOAM907", active.Data["foam.code"]);
        Assert.NotNull(active.Data["foam.step"]);
        Assert.NotNull(active.Data["foam.location"]);
        Assert.Equal(stripped.Message, active.Message);
    }

    [Fact]
    public async Task Run_Should_MapTheBodyFrame_When_ACompiledUsingBodyThrows()
    {
        // arrange
        using var probe = new SiteProbe("body-throw");

        // act
        var fault = await Assert.ThrowsAsync<IOException>(() =>
            StepRuntime.Default.RunAsync(SitedWork.Plan, new SitedWork(probe), default).AsTask()
        );

        // assert
        var trace = fault.StackTrace!;
        Assert.Contains($" in {AuthoredPath()}:line {SitedWork.BodyLine}", trace, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"__FoamSite_\w+\.(Body|Release|Acquire)\(", trace);
        Assert.DoesNotContain("__FoamBuildNodes", trace, StringComparison.Ordinal);
        Assert.DoesNotContain("Foam.StepRuntime.RunUsing", trace, StringComparison.Ordinal);
        Assert.DoesNotContain("Foam.StepRuntime.RunCleanup", trace, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_Should_PropagateTheDisposeFault_When_ProvideCouldTranslateItsToken()
    {
        // arrange
        using var source = new CancellationTokenSource();
        using var other = new CancellationTokenSource();
        var sources = new[] { source, other };
        int next = 0;
        var plan = ImplicitSitedDispose.Plan;

        // act
        var report = await PlanParity.CompareAsync(plan, () =>
            new(new ImplicitSitedDispose(new CancelingDisposable(sources[next++])), default)
            {
                ExceptionIdentity = Identify
            });
        using var live = new CancellationTokenSource();
        var owner = new CancelingDisposable(live);
        var error = await Assert.ThrowsAsync<CleanupException>(() =>
            TestExecutor
                .ExecuteAsync(new ImplicitSitedDispose(owner), cancellationToken: TestContext.Current.CancellationToken)
                .AsTask()
        );

        // assert
        Assert.True(report.HasCompiledRoot);
        report.EnsureEquivalent();
        Assert.Same(owner.Fault, error.InnerException);
        Assert.Null(error.BodyException);
        Assert.Null(error.BodyFailure);
        Assert.Equal("FOAM923", error.Data["foam.code"]);
    }

    [Theory]
    [InlineData("inline")]
    [InlineData("suspended")]
    public async Task RunAsync_Should_MapTheBodyFrame_When_ACompiledUsingBodyThrows(string mode)
    {
        // arrange
        using var probe = new SiteProbe("body-throw");
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (mode == "inline")
        {
            gate.SetResult();
        }

        // act
        var pending = new AsyncSitedWork(probe, gate.Task).RunAsync(default);
        Assert.Equal(mode == "inline", pending.IsCompleted);
        gate.TrySetResult();
        var fault = await Assert.ThrowsAsync<IOException>(() => pending.AsTask());

        // assert
        var trace = fault.StackTrace!;
        Assert.Contains($" in {AuthoredPath()}:line {AsyncSitedWork.BodyLine}", trace, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"__FoamSite_\w+\.(Body|Release|Acquire)\(", trace);
        Assert.DoesNotContain("Foam.StepRuntime.RunUsing", trace, StringComparison.Ordinal);
    }

    private static async Task AssertOutcomeAsync(Plan<SitedWork, int> plan, string outcome)
    {
        using var probe = new SiteProbe(outcome);
        Result<int> result = default;
        var exception = await Record.ExceptionAsync(async () =>
        {
            result = await probe.Context.Runtime.RunAsync(plan, new SitedWork(probe), probe.Context);
        });
        switch (outcome)
        {
            case "body-fail":
                Assert.Null(exception);
                Assert.Equal("body", result.Error.Value);
                break;
            case "body-throw":
                Assert.IsType<IOException>(exception);
                break;
            case "release-throw":
                Assert.IsType<FormatException>(exception);
                break;
            case "both-throw":
                var compiled = Assert.IsType<CleanupException>(exception);
                using (var walker = new SiteProbe(outcome))
                {
                    var walked = await Assert.ThrowsAsync<CleanupException>(() =>
                        walker
                            .Context.Runtime.RunAsync(
                                plan.WithoutCompiledMethods(),
                                new SitedWork(walker),
                                walker.Context)
                            .AsTask()
                    );
                    Assert.Equal("FOAM917", compiled.Data["foam.code"]);
                    foreach (var key in new[] { "foam.code", "foam.step", "foam.location" })
                    {
                        Assert.NotNull(compiled.Data[key]);
                        Assert.Equal(walked.Data[key], compiled.Data[key]);
                    }
                }
                break;
            default:
                Assert.Null(exception);
                Assert.Equal(42, result.Value);
                Assert.Equal(outcome == "cancel-in-release", probe.Context.CancellationToken.IsCancellationRequested);
                break;
        }
    }

    private static string AuthoredPath([CallerFilePath] string path = "") => path;

    private static string Identify(Exception error) => error.Message;

    private static PlanExecutionProbe<SitedWork> Probe(SiteProbe probe)
        => new(new(probe), probe.Context) { EventSnapshot = () => probe.Events, ExceptionIdentity = Identify };
}

[Step]
internal sealed partial record SitedWork(SiteProbe Probe)
{
    internal const int BodyLine = 239;

    private IStep<int> Execute()
        => Ok(35)
            .Then(capture =>
                Using(
                        Ok(7),
                        resource => SitedResources.SitedBody(Probe, capture + resource),
                        resource => SitedResources.SitedRelease(Probe, resource, "release"))
                    .Finally(SitedResources.SitedRelease(Probe, 7, "outer"))
            );
}

[Step]
internal sealed partial record AsyncSitedWork(SiteProbe Probe, Task Gate)
{
    internal const int BodyLine = 256;

    private IStep<int> Execute()
        => Provide(
            Ok(35)
                .Then(capture =>
                    Using(
                            Ok(Probe.Acquire(7)),
                            resource => SitedResources.AsyncSitedBody(Probe, Probe.BuildBody(capture + resource), Gate),
                            resource => SitedResources.SitedRelease(Probe, resource, "release"))
                        .Finally(SitedResources.SitedRelease(Probe, 7, "outer"))
                ),
            "scope");
}

[Step]
internal sealed partial record ImplicitSitedDispose(CancelingDisposable Resource)
{
    private IStep<int> Execute() => Provide(Using(Ok(Resource), _ => Ok(42)), Resource.Token, () => Error("elapsed"));
}

internal sealed class CancelingDisposable(CancellationTokenSource source) : IAsyncDisposable
{
    internal CancellationToken Token => source.Token;

    internal OperationCanceledException Fault { get; } = new("dispose", innerException: null, source.Token);

    public ValueTask DisposeAsync()
    {
        source.Cancel();
        return ValueTask.FromException(Fault);
    }
}

[Step]
internal sealed partial record NullSitedResource
{
    private IStep<int> Execute() => Provide(Ok(42), (string)null!);
}

internal static partial class SitedResources
{
    [Step]
    internal sealed partial record SitedBody(SiteProbe Probe, int Value)
    {
        private Result<int> Execute() => Probe.Body(Value) ? Ok(Value) : Error("body");
    }

    [Step]
    internal sealed partial record AsyncSitedBody(SiteProbe Probe, int Value, Task Gate)
    {
        private async ValueTask<Result<int>> Execute(CancellationToken cancellationToken)
        {
            await Gate.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return Probe.Body(Value) ? Ok(Value) : Error("body");
        }
    }

    [Step]
    internal sealed partial record SitedRelease(SiteProbe Probe, int Value, string Name)
    {
        private void Execute(StepContext context) => Probe.Release(Name, Value, context.CancellationToken);
    }
}

internal sealed class SiteProbe(string outcome) : IDisposable
{
    private readonly CancellationTokenSource _source = new();

    public List<string> Events { get; } = [];

    public StepContext Context => StepRuntime.Default.CreateContext(cancellationToken: _source.Token);

    public bool CancelInAcquire { get; init; }

    public List<int> BodyConstructions { get; } = [];

    public int Acquire(int value)
    {
        if (CancelInAcquire)
        {
            Cancel();
        }
        return value;
    }

    public int BuildBody(int value)
    {
        BodyConstructions.Add(value);
        return value;
    }

    public void Cancel() => _source.Cancel();

    public bool Body(int value)
    {
        Events.Add($"body:{value}");
        return outcome switch
        {
            "body-fail" => false,
            "body-throw" or "both-throw" => throw new IOException("body"),
            _ => true
        };
    }

    public void Release(string name, int value, CancellationToken token)
    {
        Events.Add($"{name}:{value}:{token.IsCancellationRequested}");
        if (name == "outer")
        {
            return;
        }
        if (outcome == "cancel-in-release")
        {
            _source.Cancel();
            token.ThrowIfCancellationRequested();
        }
        if (outcome is "release-throw" or "both-throw")
        {
            throw new FormatException("release");
        }
    }

    public void Dispose() => _source.Dispose();
}
