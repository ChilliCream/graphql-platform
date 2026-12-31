using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using static Foam.Flow;
using static Foam.Tests.LineSitesExtensions;

namespace Foam.Tests;

public sealed class CompiledSiteLineTests
{
    [Theory]
    [InlineData("finally", LineFinally.SiteLine)]
    [InlineData("explicit", LineUsing.BodyLine)]
    [InlineData("provide", LineProvide.BodyLine)]
    public async Task Run_Should_MapTheCompositionFrame_When_ACompiledSiteThrows(string site, int line)
    {
        // arrange
        Func<ValueTask<Result<int>>> run = site switch
        {
            "finally" => () => StepRuntime.Default.RunAsync(LineFinally.Plan, new LineFinally(), default),
            "explicit" => () => StepRuntime.Default.RunAsync(LineUsing.Plan, new LineUsing(), default),
            _ => () => StepRuntime.Default.RunAsync(LineProvide.Plan, new LineProvide(), default)
        };

        // act
        var fault = await Assert.ThrowsAsync<IOException>(() => run().AsTask());

        // assert
        AssertFrame(fault, @"\.RunAsync\(", line);
    }

    [Theory]
    [InlineData("finally", "inline", LineAsyncFinally.SiteLine)]
    [InlineData("finally", "suspended", LineAsyncFinally.SiteLine)]
    [InlineData("explicit", "inline", LineAsyncUsing.SiteLine)]
    [InlineData("explicit", "suspended", LineAsyncUsing.SiteLine)]
    [InlineData("implicit", "inline", LineImplicitUsing.SiteLine)]
    [InlineData("implicit", "suspended", LineImplicitUsing.SiteLine)]
    [InlineData("provide", "inline", LineAsyncProvide.SiteLine)]
    [InlineData("provide", "suspended", LineAsyncProvide.SiteLine)]
    [InlineData("translate", "inline", LineTranslatedProvide.SiteLine)]
    [InlineData("translate", "suspended", LineTranslatedProvide.SiteLine)]
    public async Task RunAsync_Should_MapTheCompositionFrame_When_ACompiledSiteThrows(string site, string mode, int line)
    {
        // arrange
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (mode == "inline")
        {
            gate.SetResult();
        }
        IStep<int> request = site switch
        {
            "finally" => new LineAsyncFinally(gate.Task),
            "explicit" => new LineAsyncUsing(gate.Task),
            "implicit" => new LineImplicitUsing(gate.Task, new LineOwner()),
            "provide" => new LineAsyncProvide(gate.Task),
            _ => new LineTranslatedProvide(gate.Task)
        };

        // act
        var pending = request.RunAsync(default);
        var completedInline = pending.IsCompleted;
        gate.TrySetResult();
        var fault = await Assert.ThrowsAsync<IOException>(() => pending.AsTask());

        // assert
        Assert.Equal(mode == "inline", completedInline);
        AssertFrame(fault, @"\.RunAsync\(", line);
    }

    [Fact]
    public async Task RunAsync_Should_MapTheReleaseFrame_When_ImplicitDisposalThrows()
    {
        // arrange
        var request = new LineImplicitUsing(Task.CompletedTask, new LineOwner(new IOException("dispose")));

        // act
        var fault = await Assert.ThrowsAsync<IOException>(() => request.RunAsync(default).AsTask());

        // assert
        AssertFrame(fault, @"\.__FoamSite_\w+_Release\(", LineImplicitUsing.SiteLine);
    }

    [Fact]
    public async Task RunAsync_Should_MapTheCompositionFrame_When_TheResourceOfAnInlineProvideIsNull()
    {
        // arrange
        var request = new LineNullResource();

        // act
        var fault = await Assert.ThrowsAsync<ArgumentNullException>(() => request.RunAsync(default).AsTask());

        // assert
        Assert.Equal("FOAM907", fault.Data["foam.code"]);
        AssertFrame(fault, @"\.RunAsync\(", LineNullResource.SiteLine);
    }

    [Fact]
    public async Task RunAsync_Should_MapTheCompositionFrame_When_AnExpressionAfterAnInlineProvideThrows()
    {
        // arrange
        var request = new LineProvideThenThrow();

        // act
        var fault = await Assert.ThrowsAsync<IOException>(() => request.RunAsync(default).AsTask());

        // assert
        AssertFrame(fault, @"\.RunAsync\(", LineProvideThenThrow.SiteLine);
    }

    private static void AssertFrame(Exception fault, string method, int line, [CallerFilePath] string path = "")
        => Assert.Matches($@"{method}[^\r\n]* in {Regex.Escape(path)}:line {line}\b", fault.StackTrace);
}

[Step]
internal sealed partial record LineFinally
{
    internal const int SiteLine = 120;

    private IStep<int> Execute()
        => LineThrow().Finally(
            LineRelease()
        );
}

[Step]
internal sealed partial record LineUsing
{
    internal const int BodyLine = 132;

    private IStep<int> Execute()
        => Using(
            Ok(1), _ => LineThrow(),
            _ => LineRelease());
}

[Step]
internal sealed partial record LineProvide
{
    internal const int BodyLine = 143;

    private IStep<int> Execute()
        => Provide(
            LineThrow(),
            "scope");
}

[Step]
internal sealed partial record LineAsyncFinally(Task Gate)
{
    internal const int SiteLine = 153;

    private IStep<int> Execute()
        => LineAwait(Gate).Finally(
            LineRelease()
        );
}

[Step]
internal sealed partial record LineAsyncUsing(Task Gate)
{
    internal const int SiteLine = 164;

    private IStep<int> Execute()
        => Using(
            Ok(1), _ => LineAwait(Gate),
            _ => LineRelease());
}

[Step]
internal sealed partial record LineImplicitUsing(Task Gate, LineOwner Owner)
{
    internal const int SiteLine = 175;

    private IStep<int> Execute()
        => Using(
            Ok(Owner),
            _ => LineAwait(Gate, Owner.Fault));
}

[Step]
internal sealed partial record LineAsyncProvide(Task Gate)
{
    internal const int SiteLine = 186;

    private IStep<int> Execute()
        => Provide(
            LineAwait(Gate),
            "scope");
}

[Step]
internal sealed partial record LineTranslatedProvide(Task Gate)
{
    internal const int SiteLine = 197;

    private IStep<int> Execute()
        => Provide(
            LineAwait(Gate), CancellationToken.None,
            () => Error("canceled"));
}

[Step]
internal sealed partial record LineNullResource
{
    internal const int SiteLine = 207;

    private IStep<int> Execute() => Provide(Ok(1), LineOwner.Missing()).Then(value => Ok(value));
}

[Step]
internal sealed partial record LineProvideThenThrow
{
    internal const int SiteLine = 215;

    private IStep<int> Execute() => Provide(Ok(1), "scope").Then(value => Ok(LineOwner.Fail(value)));
}

internal static partial class LineSites
{
    [Step]
    internal sealed partial record LineThrow
    {
        private int Execute() => throw new IOException("body");
    }

    [Step]
    internal sealed partial record LineAwait(Task Gate, IOException? ReleaseFault = null)
    {
        private async ValueTask<int> Execute()
        {
            await Gate.ConfigureAwait(false);
            return ReleaseFault is null ? throw new IOException("body") : 42;
        }
    }

    [Step]
    internal sealed partial record LineRelease
    {
        private void Execute() { }
    }
}

internal sealed class LineOwner(IOException? fault = null) : IAsyncDisposable
{
    public IOException? Fault => fault;

    public static string Missing() => null!;

    public static int Fail(int value) => throw new IOException($"after {value}");

    public ValueTask DisposeAsync() => fault is null ? ValueTask.CompletedTask : ValueTask.FromException(fault);
}
