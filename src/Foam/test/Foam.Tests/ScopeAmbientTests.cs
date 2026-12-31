using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using static Foam.Flow;
using static Foam.Tests.ScopeAmbient.AmbientStepsExtensions;

namespace Foam.Tests.ScopeAmbient;

// Within a composition, a step reads the AsyncLocal values that the synchronous steps before it wrote, also across the
// parts of Using, Finally and Provide. An asynchronous step keeps its writes to itself, and so does an operator that
// calls one.
public sealed class ScopeAmbientTests
{
    internal static readonly AsyncLocal<string?> Ambient = new();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Using_Should_ShareTheAmbientValue_When_EveryPartIsSynchronous(bool compiled)
        => AssertReads(
            compiled,
            SynchronousUsing.Plan,
            log => new SynchronousUsing(log),
            "acquire caller, body acquire, release body, after release");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Finally_Should_ShareTheAmbientValue_When_EveryPartIsSynchronous(bool compiled)
        => AssertReads(
            compiled,
            SynchronousFinally.Plan,
            log => new SynchronousFinally(log),
            "body caller, cleanup body, after cleanup");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Provide_Should_ShareTheAmbientValue_When_TheBodyIsSynchronous(bool compiled)
        => AssertReads(
            compiled,
            SynchronousProvide.Plan,
            log => new SynchronousProvide(log),
            "body caller, after body");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Using_Should_KeepTheAmbientValueToItself_When_ThePartsCallAnAsynchronousStep(bool compiled)
        => AssertReads(
            compiled,
            AsynchronousUsing.Plan,
            log => new AsynchronousUsing(log),
            "acquire caller, body acquire, release acquire, after caller");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Finally_Should_KeepTheAmbientValueToItself_When_TheCleanupIsAsynchronous(bool compiled)
        => AssertReads(
            compiled,
            AsynchronousCleanup.Plan,
            log => new AsynchronousCleanup(log),
            "body caller, cleanup body, after caller");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ParallelForEach_Should_LeaveTheAmbientValueOfItsSource_When_ItEnds(bool compiled)
        => AssertReads(compiled, AmbientSource.Plan, log => new AmbientSource(log), "item source, after source");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Finally_Should_ShareTheAmbientValueWithEveryCleanup_When_TheBodyThrows(bool compiled)
    {
        // arrange
        var log = new List<string>();
        var plan = Select(ThrowingBody.Plan, compiled);

        // act
        await Assert.ThrowsAsync<IOException>(() =>
            StepRuntime.Default.RunAsync(plan, new ThrowingBody(log), default).AsTask()
        );

        // assert
        Assert.Equal(["inner thrown", "outer inner"], log);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Using_Should_ReportOnlyTheInnerFault_When_AnInnerCleanupReplacesTheFailure(bool compiled)
    {
        // arrange
        var plan = Select(FailingCleanups.Plan, compiled);

        // act
        var outer = await Assert.ThrowsAsync<CleanupException>(() =>
            StepRuntime.Default.RunAsync(plan, new FailingCleanups(), default).AsTask()
        );

        // assert
        var inner = Assert.IsType<CleanupException>(outer.BodyException);
        Assert.Null(outer.BodyFailure);
        Assert.IsType<Declined>(inner.BodyFailure?.Value);
        Assert.Equal(("outer", "inner"), (outer.InnerException!.Message, inner.InnerException!.Message));
    }

    [Theory]
    [InlineData("using", CanceledUsing.SiteLine)]
    [InlineData("finally", CanceledFinally.SiteLine)]
    [InlineData("provide", CanceledProvide.SiteLine)]
    [InlineData("whenall", CanceledWhenAll.SiteLine)]
    [InlineData("parallel", CanceledParallel.SiteLine)]
    public async Task RunAsync_Should_MapTheCancellationCheck_When_TheOperatorIsNotStarted(string site, int line)
    {
        // arrange
        // The plan evaluates what Finally and Provide get before it reaches the operator.
        using var source = new CancellationTokenSource();
        var context = StepRuntime.Default.CreateContext(cancellationToken: source.Token);
        if (site is not ("finally" or "provide"))
        {
            source.Cancel();
        }

        Func<Task> run = site switch
        {
            "using" => () => new CanceledUsing().RunAsync(context).AsTask(),
            "finally" => () => new CanceledFinally(source).RunAsync(context).AsTask(),
            "provide" => () => new CanceledProvide(source).RunAsync(context).AsTask(),
            "whenall" => () => new CanceledWhenAll().RunAsync(context).AsTask(),
            _ => () => new CanceledParallel().RunAsync(context).AsTask()
        };

        // act
        var fault = await Assert.ThrowsAsync<OperationCanceledException>(run);

        // assert
        AssertFrame(fault, @"\.RunAsync\(", line);
    }

    [Fact]
    public async Task RunAsync_Should_MapTheCancellationCheck_When_ThePartOfAnOperatorIsNotStarted()
    {
        // arrange
        using var source = new CancellationTokenSource();
        var context = StepRuntime.Default.CreateContext(cancellationToken: source.Token);

        // act
        var fault = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            new CanceledBody(source).RunAsync(context).AsTask()
        );

        // assert
        AssertFrame(fault, @"\.__FoamSite_\w+_Body\(", CanceledBody.SiteLine);
    }

    internal static IEnumerable<int> WriteSource(string value)
    {
        Ambient.Value = value;
        return [1];
    }

    internal static string CancelNow(CancellationTokenSource source)
    {
        source.Cancel();
        return "canceled";
    }

    private static async Task AssertReads<TStep, TResult>(
        bool compiled,
        Plan<TStep, TResult> plan,
        Func<List<string>, TStep> create,
        string expected)
        where TStep : IStep<TResult>
    {
        // arrange
        var log = new List<string>();
        Ambient.Value = "caller";

        // act
        var result = await StepRuntime.Default.RunAsync(Select(plan, compiled), create(log), default);

        // assert
        Assert.True(result.IsOk);
        Assert.Equal(expected, string.Join(", ", log));
        Assert.Equal("caller", Ambient.Value);
    }

    private static Plan<TStep, TResult> Select<TStep, TResult>(Plan<TStep, TResult> plan, bool compiled)
        where TStep : IStep<TResult>
        => compiled ? plan : plan.RewriteWithoutCompiledMethods();

    private static void AssertFrame(Exception fault, string method, int line, [CallerFilePath] string path = "")
        => Assert.Matches($@"{method}[^\r\n]* in {Regex.Escape(path)}:line {line}\b", fault.StackTrace);
}

internal sealed record Declined;

// Notes what it reads, then writes its own name.
internal static partial class AmbientSteps
{
    [Step]
    internal sealed partial record Mark(List<string> Log, string Name)
    {
        private void Execute()
        {
            Log.Add($"{Name} {ScopeAmbientTests.Ambient.Value}");
            ScopeAmbientTests.Ambient.Value = Name;
        }
    }

    [Step]
    internal sealed partial record MarkAsync(List<string> Log, string Name)
    {
        private async Task Execute()
        {
            Log.Add($"{Name} {ScopeAmbientTests.Ambient.Value}");
            ScopeAmbientTests.Ambient.Value = Name;
            await Task.CompletedTask;
        }
    }

    [Step]
    internal sealed partial record MarkAndThrow
    {
        private void Execute()
        {
            ScopeAmbientTests.Ambient.Value = "thrown";
            throw new IOException("body");
        }
    }

    [Step]
    internal sealed partial record Throw(string Message)
    {
        private void Execute() => throw new IOException(Message);
    }

    [Step]
    internal sealed partial record Decline
    {
        private Result<Unit> Execute() => Error(new Declined());
    }

    [Step]
    internal sealed partial record Echo(string Value)
    {
        private Task<string> Execute() => Task.FromResult(Value);
    }

    [Step]
    internal sealed partial record Number(int Value)
    {
        private int Execute() => Value;
    }

    [Step]
    internal sealed partial record Cancel(CancellationTokenSource Source)
    {
        private void Execute() => Source.Cancel();
    }

    [Step]
    internal sealed partial record NumberAsync(int Value)
    {
        private Task<int> Execute() => Task.FromResult(Value);
    }
}

[Step]
internal sealed partial record SynchronousUsing(List<string> Log)
{
    private IStep<Unit> Execute()
        => Using(Mark(Log, "acquire"), _ => Mark(Log, "body"), _ => Mark(Log, "release")).Then(_ => Mark(Log, "after"));
}

[Step]
internal sealed partial record SynchronousFinally(List<string> Log)
{
    private IStep<Unit> Execute() => Mark(Log, "body").Finally(Mark(Log, "cleanup")).Then(_ => Mark(Log, "after"));
}

[Step]
internal sealed partial record SynchronousProvide(List<string> Log)
{
    private IStep<Unit> Execute() => Provide(Mark(Log, "body"), "resource").Then(_ => Mark(Log, "after"));
}

[Step]
internal sealed partial record AsynchronousUsing(List<string> Log)
{
    private IStep<Unit> Execute()
        => Using(Mark(Log, "acquire"), _ => MarkAsync(Log, "body"), _ => Mark(Log, "release"))
            .Then(_ => Mark(Log, "after"));
}

[Step]
internal sealed partial record AsynchronousCleanup(List<string> Log)
{
    private IStep<Unit> Execute() => Mark(Log, "body").Finally(MarkAsync(Log, "cleanup")).Then(_ => Mark(Log, "after"));
}

[Step]
internal sealed partial record AmbientSource(List<string> Log)
{
    private IStep<Unit> Execute()
        => ParallelForEach(ScopeAmbientTests.WriteSource("source"), _ => MarkAsync(Log, "item"))
            .Then(_ => Mark(Log, "after"));
}

[Step]
internal sealed partial record ThrowingBody(List<string> Log)
{
    private IStep<Unit> Execute() => MarkAndThrow().Finally(Mark(Log, "inner")).Finally(Mark(Log, "outer"));
}

[Step]
internal sealed partial record FailingCleanups
{
    private IStep<Unit> Execute() => Using(Number(1), _ => Decline().Finally(Throw("inner")), _ => Throw("outer"));
}

[Step]
internal sealed partial record CanceledUsing
{
    internal const int SiteLine = 330;

    private IStep<int> Execute() => Using(Number(1), value => Number(value), _ => Throw("release"));
}

[Step]
internal sealed partial record CanceledFinally(CancellationTokenSource Source)
{
    internal const int SiteLine = 338;

    private IStep<int> Execute() => Number(1).Finally(Throw(ScopeAmbientTests.CancelNow(Source)));
}

[Step]
internal sealed partial record CanceledProvide(CancellationTokenSource Source)
{
    internal const int SiteLine = 346;

    private IStep<string> Execute() => Provide(Echo("value"), ScopeAmbientTests.CancelNow(Source));
}

[Step]
internal sealed partial record CanceledWhenAll
{
    internal const int SiteLine = 354;

    private IStep<(int, int)> Execute() => WhenAll(Number(1), Number(2));
}

[Step]
internal sealed partial record CanceledParallel
{
    internal const int SiteLine = 363;

    private IStep<ImmutableArray<int>> Execute()
        => ParallelForEach(ScopeAmbientTests.WriteSource("source"), value => NumberAsync(value));
}

[Step]
internal sealed partial record CanceledBody(CancellationTokenSource Source)
{
    internal const int SiteLine = 371;

    private IStep<int> Execute() => Using(Cancel(Source), _ => NumberAsync(1), _ => Mark([], "release"));
}
