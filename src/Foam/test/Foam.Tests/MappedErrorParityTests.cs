using Foam.Resilience;
using Foam.Testing;
using static Foam.Flow;

namespace Foam.Tests;

public sealed class MappedErrorParityTests
{
    [Fact]
    public async Task MapError_Should_UseTheRuntimeType_When_TheArmReturnsObject()
    {
        // arrange
        var payload = new MappedErrorDerived();
        var step = new MapErrorObjectArm(static () => false, payload);
        var plan = MapErrorObjectArm.Plan;
        Assert.True(plan.Root.HasCompiledMethod);

        // act
        var fluent = await TestExecutor.ExecuteAsync(
            step.BuildFluent(),
            cancellationToken: TestContext.Current.CancellationToken);
        var compiled = await StepRuntime.Default.ExecuteAsync(plan, step, default);
        var walked = await StepRuntime.Default.ExecuteAsync(plan.WithoutCompiledMethods(), step, default);

        // assert
        foreach (var result in new[] { fluent, compiled, walked })
        {
            Assert.Same(payload, result.Error.Value);
            Assert.Equal(typeof(MappedErrorDerived), result.Error.Type);
        }
    }

    [Theory]
    [InlineData("fluent")]
    [InlineData("compiled")]
    [InlineData("walked")]
    public async Task MapError_Should_UseTheRuntimeTagForProjectionAndRetry_When_TheArmReturnsAKnownBaseType(
        string mode)
    {
        var calls = 0;
        var payload = new MappedErrorDerived();
        var step = new MapErrorTypedArm(() => ++calls == 2, payload);
        var plan = MapErrorTypedArm.Plan;
        Assert.True(plan.Root.HasCompiledMethod);
        IStep<int> child = mode switch
        {
            "fluent" => step.BuildFluent(),
            "compiled" => step,
            _ => new WalkedMapError<MapErrorTypedArm>(step, plan.WithoutCompiledMethods())
        };
        var executor = new StepExecutor();
        var token = TestContext.Current.CancellationToken;

        var failure = await executor.ExecuteAsync(child.Retry(Schedule.On<MappedErrorBase>(Schedule.Recurs(1))), token);
        Assert.Equal(1, calls);
        Assert.Equal(typeof(MappedErrorDerived), failure.Error.Type);
        Assert.Same(payload, failure.Error.Value);
        Assert.Same(
            payload,
            ((MapErrorTypedArm.Error.IUnionMembers)MapErrorTypedArm.Result.From(failure.Error).Error).Value);
        Assert.Throws<InvalidOperationException>(() => MapErrorTypedArm.Result.From(Error<object>(payload)));
        Assert.Throws<InvalidOperationException>(() => MapErrorTypedArm.Result.From(Error(new MappedErrorOriginal())));

        calls = 0;
        var success = await executor.ExecuteAsync(
            child.Retry(Schedule.On<MappedErrorDerived>(Schedule.Recurs(1))),
            token);
        Assert.Equal(2, calls);
        Assert.Equal(42, success.Value);
    }

    [Theory]
    [InlineData("null", "MapError returned null.")]
    [InlineData("step", "MapError returned a step.")]
    [InlineData("unexecuted step", "MapError returned a step.")]
    [InlineData("different step result type", "MapError returned a step.")]
    public async Task MapError_Should_ReportFoam925_When_AnObjectArmReturnsAnInvalidValue(string kind, string message)
    {
        // arrange
        object? payload = kind switch
        {
            "step" => Ok(7),
            "unexecuted step" => MapErrorInputs.MapErrorInput(static () =>
                throw new InvalidOperationException("Step was executed.")
            ),
            "different step result type" => Ok("value"),
            _ => null
        };
        var step = new MapErrorObjectArm(static () => false, payload!);
        var plan = MapErrorObjectArm.Plan;
        Assert.True(plan.Root.HasCompiledMethod);

        // act
        var fluent = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await TestExecutor.ExecuteAsync(
                step.BuildFluent(),
                cancellationToken: TestContext.Current.CancellationToken)
        );
        var compiled = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await StepRuntime.Default.ExecuteAsync(plan, step, default)
        );
        var walked = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await StepRuntime.Default.ExecuteAsync(plan.WithoutCompiledMethods(), step, default)
        );

        // assert
        Assert.Equal("FOAM925", fluent.Data["foam.code"]);
        Assert.Contains(message, fluent.Message);
        foreach (var error in new[] { compiled, walked })
        {
            Assert.Equal("FOAM925", error.Data["foam.code"]);
            Assert.Equal(fluent.Message, error.Message);
            Assert.DoesNotContain("Foam.StepRuntime.TranslateMappedError", error.StackTrace);
        }
    }

    [Fact]
    public async Task MapError_Should_UseTheReplacementTag_When_AnObjectArmReturnsAFailure()
    {
        // arrange
        var payload = new MappedErrorDerived();
        var step = new MapErrorObjectArm(static () => false, Error<MappedErrorBase>(payload));
        var plan = MapErrorObjectArm.Plan;
        Assert.True(plan.Root.HasCompiledMethod);

        // act
        var fluent = await TestExecutor.ExecuteAsync(
            step.BuildFluent(),
            cancellationToken: TestContext.Current.CancellationToken);
        var compiled = await StepRuntime.Default.ExecuteAsync(plan, step, default);
        var walked = await StepRuntime.Default.ExecuteAsync(plan.WithoutCompiledMethods(), step, default);

        // assert
        foreach (var result in new[] { fluent, compiled, walked })
        {
            Assert.Same(payload, result.Error.Value);
            Assert.Equal(typeof(MappedErrorBase), result.Error.Type);
        }
    }

    [Theory]
    [InlineData("fluent")]
    [InlineData("compiled")]
    [InlineData("walked")]
    public async Task Retry_Should_RunAnotherAttempt_When_AnObjectArmReturnsTheSelectedError(string mode)
    {
        // arrange
        var calls = 0;
        var step = new MapErrorObjectArm(() => ++calls == 2, new MappedErrorDerived());
        Assert.True(MapErrorObjectArm.Plan.Root.HasCompiledMethod);
        var child = mode switch
        {
            "fluent" => step.BuildFluent(),
            "compiled" => (IStep<int>)step,
            _ => new WalkedMapError<MapErrorObjectArm>(step, MapErrorObjectArm.Plan.WithoutCompiledMethods())
        };
        IStep<int> retry = child.Retry(Schedule.On<MappedErrorDerived>(Schedule.Recurs(1)));

        // act
        var result = await TestExecutor.ExecuteAsync(retry, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(2, calls);
        Assert.Equal(42, result.Value);
    }

    [Theory]
    [InlineData("struct default")]
    [InlineData("class new")]
    [InlineData("struct new")]
    [InlineData("nested default")]
    public async Task MapError_Should_KeepTheValueAndType_When_AnArmIsTargetTyped(string arm)
    {
        // arrange
        object expected = arm == "class new" ? new MappedErrorDerived() : new MappedErrorCode(0);
        var execution = arm switch
        {
            "struct default" => Capture(new MapErrorDefaultArm(false), MapErrorDefaultArm.Plan),
            "class new" => Capture(new MapErrorNewClassArm(false), MapErrorNewClassArm.Plan),
            "struct new" => Capture(new MapErrorNewStructArm(false), MapErrorNewStructArm.Plan),
            _ => Capture(new MapErrorNestedDefaultArm(false), MapErrorNestedDefaultArm.Plan)
        };

        // act
        foreach (var run in execution)
        {
            var result = await run();

            // assert
            Assert.False(result.IsOk);
            Assert.Equal(expected, result.Error.Value);
            Assert.Equal(expected.GetType(), result.Error.Type);
        }
    }

    private static Func<ValueTask<Result<int>>>[] Capture<TRoot>(TRoot step, Plan<TRoot, int> plan)
        where TRoot : IStep<int>, ITargetTypedMapError
    {
        Assert.True(plan.Root.HasCompiledMethod);

        return
        [
            () =>
                TestExecutor.ExecuteAsync(step.BuildFluent(), cancellationToken: TestContext.Current.CancellationToken),
            () => StepRuntime.Default.ExecuteAsync(plan, step, default),
            () => StepRuntime.Default.ExecuteAsync(plan.WithoutCompiledMethods(), step, default)
        ];
    }

    private sealed record WalkedMapError<TRoot>(TRoot Step, Plan<TRoot, int> Plan) : IStep<int> where TRoot : IStep<int>
    {
        private static readonly Plan<WalkedMapError<TRoot>, int> s_plan = new(
            PlanNode.LeafAsync<WalkedMapError<TRoot>, int>(
                static (ref step, context) => step.Execute(context),
                CallContract.Empty,
                []));

        IPlan<int> IStep<int>.Plan => s_plan;

        private ValueTask<Result<int>> Execute(StepContext context)
            => context.Runtime.ExecuteAsync(Plan, Step, context);
    }
}

[Step]
public sealed partial record MapErrorObjectArm(Func<bool> Succeeds, object Payload)
{
    internal IStep<int> BuildFluent() => Execute();

    private IStep<int> Execute() => MapErrorInputs.MapErrorInput(Succeeds).MapError(_ => Payload);
}

[Step]
public sealed partial record MapErrorTypedArm(Func<bool> Succeeds, MappedErrorBase Payload)
{
    internal IStep<int> BuildFluent() => Execute();

    private IStep<int> Execute() => MapErrorInputs.MapErrorInput(Succeeds).MapError(_ => Payload);
}

public static partial class MapErrorInputs
{
    [Step]
    public sealed partial record MapErrorInput(Func<bool> Succeeds)
    {
        private Result<int> Execute() => Succeeds() ? Ok(42) : Error(new MappedErrorOriginal());
    }
}

public record MappedErrorBase;

public sealed record MappedErrorDerived : MappedErrorBase;

public sealed record MappedErrorOriginal;

public readonly record struct MappedErrorCode(int Code);

public interface ITargetTypedMapError
{
    IStep<int> BuildFluent();
}

[Step]
public sealed partial record MapErrorDefaultArm(bool Known) : ITargetTypedMapError
{
    IStep<int> ITargetTypedMapError.BuildFluent() => BuildFluent();

    internal IStep<int> BuildFluent() => Execute();

    private IStep<int> Execute()
        => MapErrorInputs
            .MapErrorInput(static () => false)
            .MapError(error =>
                error switch
                {
                    MappedErrorOriginal when Known => new MappedErrorCode(1),
                    _ => default
                }
            );
}

[Step]
public sealed partial record MapErrorNewClassArm(bool Known) : ITargetTypedMapError
{
    IStep<int> ITargetTypedMapError.BuildFluent() => BuildFluent();

    internal IStep<int> BuildFluent() => Execute();

    private IStep<int> Execute()
        => MapErrorInputs
            .MapErrorInput(static () => false)
            .MapError(error =>
                error switch
                {
                    MappedErrorOriginal when Known => new MappedErrorDerived(),
                    _ => new()
                }
            );
}

[Step]
public sealed partial record MapErrorNewStructArm(bool Known) : ITargetTypedMapError
{
    IStep<int> ITargetTypedMapError.BuildFluent() => BuildFluent();

    internal IStep<int> BuildFluent() => Execute();

    private IStep<int> Execute()
        => MapErrorInputs
            .MapErrorInput(static () => false)
            .MapError(error =>
                error switch
                {
                    MappedErrorOriginal when Known => new MappedErrorCode(1),
                    _ => new()
                }
            );
}

[Step]
public sealed partial record MapErrorNestedDefaultArm(bool Known) : ITargetTypedMapError
{
    IStep<int> ITargetTypedMapError.BuildFluent() => BuildFluent();

    internal IStep<int> BuildFluent() => Execute();

    private IStep<int> Execute()
        => MapErrorInputs
            .MapErrorInput(static () => false)
            .MapError(error =>
                error switch
                {
                    MappedErrorOriginal when Known => new MappedErrorCode(1),
                    _ => Known switch
                    {
                        true => new MappedErrorCode(2),
                        false => default
                    }
                }
            );
}
