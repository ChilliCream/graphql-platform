using System.Diagnostics;
using System.Runtime.CompilerServices;
using Foam.Testing;
using static Foam.Flow;

namespace Foam.Tests;

public sealed class CompiledWholeErrorTests
{
    // Guard: both whole-error operators already preserve the declared tag on master.
    [Theory]
    [InlineData(false)] // OrElse
    [InlineData(true)] // MapError
    public async Task RunAsync_Should_PreserveInstanceAndDeclaredType_When_TheDiscardArmPassesThrough(bool mapError)
    {
        // arrange
        var payload = new WholeErrorMissing(6);
        var step = new WholeErrorPassThrough(mapError, payload);
        var plan = WholeErrorPassThrough.Plan;
        var nodes = plan.WithoutCompiledMethods();
        Assert.True(plan.Root.HasCompiledMethod);
        Assert.False(nodes.Root.HasCompiledMethod);

        // act
        var compiled = await StepRuntime.Default.RunAsync(plan, step, default);
        var walked = await StepRuntime.Default.RunAsync(nodes, step, default);

        // assert
        foreach (var result in new[] { compiled, walked })
        {
            Assert.Same(payload, result.Error.Value);
            Assert.Equal(typeof(WholeErrorBase), result.Error.Type);
            Assert.True(
                WholeErrorPassThrough.Result.From(result.Error).Error is WholeErrorBase error
                    && ReferenceEquals(payload, error));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task RunAsync_Should_PreserveRecoveryAndPayloadIdentity_When_UsingEitherPlanForm(int mode)
    {
        // arrange
        var denied = new WholeErrorDenied();
        var offline = new WholeErrorOffline(mode == 4);
        var plan = WholeErrorRecovery.Plan;
        var step = new WholeErrorRecovery(mode == 4 ? 2 : mode, denied, offline);
        Assert.True(plan.Root.HasCompiledMethod);
        var nodes = plan.WithoutCompiledMethods();
        Assert.False(nodes.Root.HasCompiledMethod);

        // act
        var compiled = await StepRuntime.Default.RunAsync(plan, step, default);
        var walked = await StepRuntime.Default.RunAsync(nodes, step, default);

        // assert
        foreach (var result in new[] { compiled, walked })
        {
            switch (mode)
            {
                case 0:
                    Assert.Equal(7, result.Value);
                    break;
                case 1:
                    Assert.Same(denied, result.Error.Value);
                    Assert.Equal(typeof(WholeErrorDenied), result.Error.Type);
                    break;
                case 2:
                    Assert.Same(offline, result.Error.Value);
                    Assert.Equal(typeof(WholeErrorOffline), result.Error.Type);
                    break;
                case 4:
                    Assert.Equal(new WholeErrorGone(9), result.Error.Value);
                    Assert.Equal(typeof(WholeErrorGone), result.Error.Type);
                    Assert.True(WholeErrorRecovery.Result.From(result.Error).Error is WholeErrorGone);
                    break;
                default:
                    Assert.Equal(8, result.Value);
                    break;
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task RunAsync_Should_MapOnlyTheMatchingFailure_When_UsingEitherPlanForm(int mode)
    {
        // arrange
        var denied = new WholeErrorDenied();
        var offline = new WholeErrorOffline(false);
        var plan = WholeErrorMapping.Plan;
        var step = new WholeErrorMapping(mode, denied, offline);
        Assert.True(plan.Root.HasCompiledMethod);
        var nodes = plan.WithoutCompiledMethods();
        Assert.False(nodes.Root.HasCompiledMethod);

        // act
        var compiled = await StepRuntime.Default.RunAsync(plan, step, default);
        var walked = await StepRuntime.Default.RunAsync(nodes, step, default);

        // assert
        foreach (var result in new[] { compiled, walked })
        {
            if (mode == 0)
            {
                Assert.Equal(new WholeErrorGone(6), result.Error.Value);
                Assert.Equal(typeof(WholeErrorGone), result.Error.Type);
            }
            else if (mode == 1)
            {
                Assert.Same(denied, result.Error.Value);
            }
            else
            {
                Assert.Same(offline, result.Error.Value);
            }
        }
    }

    [Theory]
    [InlineData(0, true)] // Switch
    [InlineData(1, true)] // Conditional
    [InlineData(2, true)] // Constant
    [InlineData(3, true)] // Pass-through
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(4, false)] // Explicit Error
    [InlineData(5, false)] // Eager conditional fallback
    [InlineData(6, false)] // Eager conditional fallback after an async source
    [InlineData(7, false)] // Step-returning handler
    public async Task RunAsync_Should_MatchTheStandaloneOperator_When_TheFailedSourceCancels(int body, bool map)
    {
        // arrange
        var denied = new WholeErrorDenied();
        var plan = WholeErrorAdmission.Plan;
        var nodes = plan.WithoutCompiledMethods();
        Assert.True(plan.Root.HasCompiledMethod);
        Assert.False(nodes.Root.HasCompiledMethod);

        // act
        var standalone = await Run(
            (step, context) =>
                TestExecutor.ExecuteAsync(step.BuildFluent(), cancellationToken: context.CancellationToken));
        var compiled = await Run((step, context) => context.Runtime.RunAsync(plan, step, context));
        var walked = await Run((step, context) => context.Runtime.RunAsync(nodes, step, context));

        // assert
        foreach (var result in new[] { standalone, compiled, walked })
        {
            if (!map)
            {
                Assert.Null(result);
            }
            else
            {
                Assert.True(result.HasValue);
                var failure = result.Value.Error;
                if (body == 3)
                {
                    Assert.Same(denied, failure.Value);
                    Assert.Equal(typeof(WholeErrorDenied), failure.Type);
                }
                else
                {
                    Assert.Equal(new WholeErrorGone(body), failure.Value);
                    Assert.Equal(typeof(WholeErrorGone), failure.Type);
                }
            }
        }

        async Task<Result<int>?> Run(Func<WholeErrorAdmission, StepContext, ValueTask<Result<int>>> run)
        {
            using var cancellation = new CancellationTokenSource();
            var handlerCalls = 0;
            var step = new WholeErrorAdmission(body, map, cancellation, denied, () => ++handlerCalls);
            try
            {
                return await run(step, StepRuntime.Default.CreateContext(cancellationToken: cancellation.Token));
            }
            catch (OperationCanceledException error)
            {
                Assert.Equal(cancellation.Token, error.CancellationToken);
                return null;
            }
            finally
            {
                Assert.True(cancellation.IsCancellationRequested);
                Assert.Equal(0, handlerCalls);
            }
        }
    }

    [Fact]
    public async Task RunAsync_Should_AwaitTheMatchingRecovery_When_BothStepsSuspend()
    {
        // arrange
        var plan = WholeErrorAsyncRecovery.Plan;
        var step = new WholeErrorAsyncRecovery();
        Assert.True(plan.Root.HasCompiledMethod);
        var nodes = plan.WithoutCompiledMethods();
        Assert.False(nodes.Root.HasCompiledMethod);

        // act
        var compiled = await StepRuntime.Default.RunAsync(plan, step, default);
        var walked = await StepRuntime.Default.RunAsync(nodes, step, default);

        // assert
        Assert.Equal(42, compiled.Value);
        Assert.Equal(compiled.Value, walked.Value);
    }

    [Fact]
    public async Task RunAsync_Should_ThrowTheCSharpSwitchException_When_NoArmMatches()
    {
        // arrange
        var denied = new WholeErrorDenied();
        var plan = WholeErrorIncomplete.Plan;
        var step = new WholeErrorIncomplete(denied);
        Assert.True(plan.Root.HasCompiledMethod);
        var nodes = plan.WithoutCompiledMethods();
        Assert.False(nodes.Root.HasCompiledMethod);

        // act
        var compiled = await Assert.ThrowsAsync<SwitchExpressionException>(() =>
            StepRuntime.Default.RunAsync(plan, step, default).AsTask()
        );
        var walked = await Assert.ThrowsAsync<SwitchExpressionException>(() =>
            StepRuntime.Default.RunAsync(nodes, step, default).AsTask()
        );

        // assert
        Assert.Same(denied, compiled.UnmatchedValue);
        Assert.Same(denied, walked.UnmatchedValue);
        var (file, line) = IncompleteSwitchLocation();
        foreach (var exception in new[] { compiled, walked })
        {
            var first = new StackTrace(exception, fNeedFileInfo: true).GetFrame(0)!;
            Assert.EndsWith(Path.GetFileName(file), first.GetFileName(), StringComparison.Ordinal);
            Assert.Equal(line, first.GetFileLineNumber());
        }
    }

    private static (string File, int Line) IncompleteSwitchLocation([CallerFilePath] string file = "")
    {
        var lines = File.ReadAllLines(file);
        var record = Array.FindIndex(lines, static line => line.StartsWith("public partial record WholeErrorIncomplete(", StringComparison.Ordinal));
        return (file, Array.FindIndex(lines, record, static line => line.Trim() == "error switch") + 1);
    }
}

public record WholeErrorBase(int Id);

public sealed record WholeErrorMissing(int Id) : WholeErrorBase(Id);

public sealed record WholeErrorDenied;

public sealed record WholeErrorOffline(bool Retry);

public sealed record WholeErrorGone(int Id);

public static partial class WholeErrors
{
    [Step]
    public partial record WholeErrorCancel(CancellationTokenSource Cancellation, WholeErrorDenied Denied)
    {
        private Result<int> Execute()
        {
            Cancellation.Cancel();
            return Error(Denied);
        }
    }

    [Step]
    public partial record WholeErrorAsyncCancel(CancellationTokenSource Cancellation, WholeErrorDenied Denied)
    {
        private async ValueTask<Result<int>> Execute()
        {
            await Task.Yield();
            Cancellation.Cancel();
            return Error(Denied);
        }
    }
}

// Rows 5 and 6 intentionally exercise the step-taking catch-all overload.
#pragma warning disable FOAM304
[Step]
public partial record WholeErrorAdmission(
    int Body,
    bool Map,
    CancellationTokenSource Cancellation,
    WholeErrorDenied Denied,
    Func<int> Handler)
{
    internal IStep<int> BuildFluent() => Execute();

    private IStep<int> Execute()
        => Map
            ? Body switch
            {
                0 => WholeErrors
                    .WholeErrorCancel(Cancellation, Denied)
                    .MapError(error =>
                        error switch
                        {
                            WholeErrorDenied => new WholeErrorGone(0),
                            _ => error
                        }
                    ),
                1 => WholeErrors
                    .WholeErrorCancel(Cancellation, Denied)
                    .MapError(error => Body == 1 ? new WholeErrorGone(1) : error),
                2 => WholeErrors.WholeErrorCancel(Cancellation, Denied).MapError(_ => new WholeErrorGone(2)),
                _ => WholeErrors.WholeErrorCancel(Cancellation, Denied).MapError(error => error)
            }
            : Body switch
            {
                0 => WholeErrors
                    .WholeErrorCancel(Cancellation, Denied)
                    .OrElse(error =>
                        error switch
                        {
                            WholeErrorDenied => Ok(0),
                            _ => error
                        }
                    ),
                1 => WholeErrors.WholeErrorCancel(Cancellation, Denied).OrElse(error => Body == 1 ? Ok(1) : error),
                2 => WholeErrors.WholeErrorCancel(Cancellation, Denied).OrElse(_ => Ok(2)),
                4 => WholeErrors
                    .WholeErrorCancel(Cancellation, Denied)
                    .OrElse(_ => (Result<int>)Error(new WholeErrorGone(4))),
                5 => WholeErrors
                    .WholeErrorCancel(Cancellation, Denied)
                    .OrElse(Body < 5 ? Ok(1) : Error(new WholeErrorGone(5))),
                6 => WholeErrors
                    .WholeErrorAsyncCancel(Cancellation, Denied)
                    .OrElse(Body < 5 ? Ok(1) : Error(new WholeErrorGone(6))),
                7 => WholeErrors
                    .WholeErrorCancel(Cancellation, Denied)
                    .OrElse(_ => WholeErrors.WholeErrorCreate(Handler())),
                _ => WholeErrors.WholeErrorCancel(Cancellation, Denied).OrElse(error => error)
            };
}

#pragma warning restore FOAM304

public static partial class WholeErrors
{
    [Step]
    public partial record WholeErrorLoad(int Mode, WholeErrorDenied Denied, WholeErrorOffline Offline)
    {
        private Result<int> Execute()
            => Mode switch
            {
                0 => Error<WholeErrorBase>(new WholeErrorMissing(6)),
                1 => Error(Denied),
                2 => Error(Offline),
                _ => Ok(8)
            };
    }

    [Step]
    public partial record WholeErrorCreate(int Id)
    {
        private int Execute() => Id + 1;
    }
}

[Step]
public partial record WholeErrorRecovery(int Mode, WholeErrorDenied Denied, WholeErrorOffline Offline)
{
    private IStep<int> Execute()
        => WholeErrors
            .WholeErrorLoad(Mode, Denied, Offline)
            .OrElse(error =>
                (
                    error switch
                    {
                        WholeErrorMissing e => WholeErrors.WholeErrorCreate(e.Id),
                        WholeErrorOffline e when e.Retry => (Result<int>)Error(new WholeErrorGone(9)),
                        _ => error
                    })
            );
}

[Step]
public partial record WholeErrorMapping(int Mode, WholeErrorDenied Denied, WholeErrorOffline Offline)
{
    private IStep<int> Execute()
        => WholeErrors
            .WholeErrorLoad(Mode, Denied, Offline)
            .MapError(error =>
                error switch
                {
                    WholeErrorMissing e => new WholeErrorGone(e.Id),
                    _ => error
                }
            );
}

public static partial class WholeErrors
{
    [Step]
    public partial record WholeErrorTaggedLoad(WholeErrorBase Payload, bool Offline)
    {
        private Result<int> Execute() => Offline ? Error(new WholeErrorOffline(false)) : Error(Payload);
    }
}

[Step]
public partial record WholeErrorPassThrough(bool MapError, WholeErrorBase Payload)
{
    private IStep<int> Execute()
        => MapError
            ? WholeErrors
                .WholeErrorTaggedLoad(Payload, false)
                .MapError(error =>
                    error switch
                    {
                        WholeErrorOffline => new WholeErrorGone(2),
                        _ => error
                    }
                )
            : WholeErrors
                .WholeErrorTaggedLoad(Payload, false)
                .OrElse(error =>
                    error switch
                    {
                        WholeErrorOffline => Ok(2),
                        _ => error
                    }
                );
}

public static partial class WholeErrors
{
    [Step]
    public partial record WholeErrorAsyncLoad
    {
        private async ValueTask<Result<int>> Execute()
        {
            await Task.Yield();
            return Error(new WholeErrorMissing(41));
        }
    }

    [Step]
    public partial record WholeErrorAsyncCreate(int Id)
    {
        private async ValueTask<int> Execute()
        {
            await Task.Yield();
            return Id + 1;
        }
    }
}

[Step]
public partial record WholeErrorAsyncRecovery
{
    private IStep<int> Execute()
        => WholeErrors
            .WholeErrorAsyncLoad()
            .OrElse(error =>
                error switch
                {
                    WholeErrorBase e => WholeErrors.WholeErrorAsyncCreate(e.Id),
                    _ => error
                }
            );
}

[Step]
public partial record WholeErrorIncomplete(WholeErrorDenied Denied)
{
#pragma warning disable CS8509, CS8846 // This test exercises an incomplete switch.
    private IStep<int> Execute()
        => WholeErrors
            .WholeErrorLoad(1, Denied, new(false))
            .OrElse(error =>
                error switch
                {
                    WholeErrorBase e => WholeErrors.WholeErrorCreate(e.Id),
                    _ when Denied is null => Ok(0)
                }
            );
#pragma warning restore CS8509, CS8846
}
