using Foam.Testing;
using static Foam.Flow;

namespace Foam.Tests;

public sealed class MapErrorSwitchTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task MapError_Should_MatchTheFluentFailure_When_AnArmNeedsSwitchTyping(int mode)
    {
        // arrange
        var step = new MapErrorSwitchConversions(mode, false, new InvalidOperationException());
        var plan = MapErrorSwitchConversions.Plan;
        var nodes = plan.WithoutCompiledMethods();
        Assert.True(plan.Root.HasCompiledMethod);
        Assert.False(nodes.Root.HasCompiledMethod);
        object expected = mode switch
        {
            0 => new MapErrorWrap(12),
            1 => (object)5,
            2 => (object)7L,
            3 => new MapErrorDerived(),
            _ => new[] { 2 }
        };

        // act
        var fluent = await TestExecutor.ExecuteAsync(
            step.BuildFluent(),
            cancellationToken: TestContext.Current.CancellationToken);
        var compiled = await StepRuntime.Default.ExecuteAsync(plan, step, default);
        var walked = await StepRuntime.Default.ExecuteAsync(nodes, step, default);

        // assert
        foreach (var result in new[] { fluent, compiled, walked })
        {
            Assert.Equal(expected.GetType(), result.Error.Type);
            if (expected is int[] values)
            {
                Assert.Equal(values, Assert.IsType<int[]>(result.Error.Value));
            }
            else
            {
                Assert.Equal(expected, result.Error.Value);
            }
        }
    }

    [Fact]
    public async Task Result_Should_ReturnTheBaseCase_When_AMappedSwitchArmCarriesADerivedInstance()
    {
        // arrange
        var payload = new MapErrorDerived();
        var step = new MapErrorStaticArm(payload, false);
        var plan = MapErrorStaticArm.Plan;
        var nodes = plan.WithoutCompiledMethods();
        Assert.True(plan.Root.HasCompiledMethod);
        Assert.False(nodes.Root.HasCompiledMethod);

        // act
        var fluent = await TestExecutor.ExecuteAsync(
            step.BuildFluent(),
            cancellationToken: TestContext.Current.CancellationToken);
        var compiled = await StepRuntime.Default.ExecuteAsync(plan, step, default);
        var walked = await StepRuntime.Default.ExecuteAsync(nodes, step, default);

        // assert
        Assert.Equal(typeof(MapErrorDerived), fluent.Error.Type);
        Assert.Same(payload, fluent.Error.Value);
        foreach (var result in new[] { compiled, walked })
        {
            Assert.Equal(typeof(MapErrorDerived), result.Error.Type);
            Assert.Same(payload, result.Error.Value);
            Assert.True(
                MapErrorStaticArm.Result.From(result.Error).Error is MapErrorBase error
                    && ReferenceEquals(payload, error));
        }
    }

    [Fact]
    public async Task MapError_Should_DeclareTheUnderlyingType_When_ASelectorReturnsANullableValue()
    {
        // arrange
        var step = new MapErrorNullableSelector(5);
        var plan = MapErrorNullableSelector.Plan;
        var nodes = plan.WithoutCompiledMethods();
        Assert.True(plan.Root.HasCompiledMethod);
        Assert.False(nodes.Root.HasCompiledMethod);

        // act
        var fluent = await TestExecutor.ExecuteAsync(
            step.BuildFluent(),
            cancellationToken: TestContext.Current.CancellationToken);
        var compiled = await StepRuntime.Default.ExecuteAsync(plan, step, default);
        var walked = await StepRuntime.Default.ExecuteAsync(nodes, step, default);

        // assert
        foreach (var result in new[] { fluent, compiled, walked })
        {
            Assert.Equal(typeof(int), result.Error.Type);
            Assert.Equal(5, Assert.IsType<int>(result.Error.Value));
            Assert.True(MapErrorNullableSelector.Result.From(result.Error).Error is int value && value == 5);
        }
    }

    // Guard: a null nullable selector reported FOAM925 before the tag changed, too.
    [Fact]
    public async Task MapError_Should_ThrowFoam925_When_ASelectorReturnsANullNullableValue()
    {
        // arrange
        var step = new MapErrorNullableSelector(null);
        var plan = MapErrorNullableSelector.Plan;
        var nodes = plan.WithoutCompiledMethods();

        // act
        var fluent = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TestExecutor
                .ExecuteAsync(step.BuildFluent(), cancellationToken: TestContext.Current.CancellationToken)
                .AsTask()
        );
        var compiled = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            StepRuntime.Default.ExecuteAsync(plan, step, default).AsTask()
        );
        var walked = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            StepRuntime.Default.ExecuteAsync(nodes, step, default).AsTask()
        );

        // assert
        foreach (var exception in new[] { fluent, compiled, walked })
        {
            Assert.Equal("FOAM925", exception.Data["foam.code"]);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MapError_Should_MatchTheFluentException_When_AnAnonymousSwitchArmReturnsNull(bool useDefault)
    {
        // arrange
        var step = new MapErrorAnonymousSwitch(useDefault, false);
        var plan = MapErrorAnonymousSwitch.Plan;
        var nodes = plan.WithoutCompiledMethods();
        Assert.True(plan.Root.HasCompiledMethod);
        Assert.False(nodes.Root.HasCompiledMethod);

        // act
        var fluent = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TestExecutor
                .ExecuteAsync(step.BuildFluent(), cancellationToken: TestContext.Current.CancellationToken)
                .AsTask()
        );
        var compiled = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            StepRuntime.Default.ExecuteAsync(plan, step, default).AsTask()
        );
        var walked = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            StepRuntime.Default.ExecuteAsync(nodes, step, default).AsTask()
        );

        // assert
        Assert.Equal("FOAM925", fluent.Data["foam.code"]);
        foreach (var exception in new[] { compiled, walked })
        {
            Assert.Equal(fluent.Data["foam.code"], exception.Data["foam.code"]);
            Assert.Equal(fluent.Message, exception.Message);
        }
    }

    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    public async Task MapError_Should_ThrowTheAuthoredException_When_TheThrowArmRuns(int mode)
    {
        // arrange
        var exception = new InvalidOperationException("MapError throw arm");
        var step = new MapErrorSwitchConversions(mode, false, exception);
        var plan = MapErrorSwitchConversions.Plan;
        var nodes = plan.WithoutCompiledMethods();
        Assert.True(plan.Root.HasCompiledMethod);
        Assert.False(nodes.Root.HasCompiledMethod);

        // act
        var fluent = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TestExecutor
                .ExecuteAsync(step.BuildFluent(), cancellationToken: TestContext.Current.CancellationToken)
                .AsTask()
        );
        var compiled = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            StepRuntime.Default.ExecuteAsync(plan, step, default).AsTask()
        );
        var walked = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            StepRuntime.Default.ExecuteAsync(nodes, step, default).AsTask()
        );

        // assert
        Assert.Same(exception, fluent);
        Assert.Same(exception, compiled);
        Assert.Same(exception, walked);
    }
}

public readonly record struct MapErrorWrap(int Code)
{
    public static implicit operator MapErrorWrap(long code) => new((int)code + 10);

    public static explicit operator MapErrorWrap(int code) => new(code + 100);
}

public record MapErrorBase;

public sealed record MapErrorDerived : MapErrorBase;

public static partial class MapErrorSwitches
{
    [Step]
    public sealed partial record MapErrorSwitchSource
    {
        private Result<string> Execute() => Error(new WholeErrorDenied());
    }
}

[Step]
public sealed partial record MapErrorSwitchConversions(int Mode, bool First, InvalidOperationException Exception)
{
    internal IStep<string> BuildFluent() => Execute();

    private IStep<string> Execute()
        => Mode switch
        {
            0 => MapErrorSwitches
                .MapErrorSwitchSource()
                .MapError(error =>
                    error switch
                    {
                        WholeErrorDenied when First => new MapErrorWrap(1),
                        _ => 2
                    }
                ),
            1 => MapErrorSwitches
                .MapErrorSwitchSource()
                .MapError(error =>
                    error switch
                    {
                        WholeErrorDenied when First => 2,
                        _ => (int?)5
                    }
                ),
            2 => MapErrorSwitches
                .MapErrorSwitchSource()
                .MapError(error =>
                    error switch
                    {
                        WholeErrorDenied when First => 1L,
                        _ => 7
                    }
                ),
            3 => MapErrorSwitches
                .MapErrorSwitchSource()
                .MapError(error =>
                    error switch
                    {
                        WholeErrorDenied when First => new MapErrorBase(),
                        _ => (MapErrorBase)new MapErrorDerived()
                    }
                ),
            4 => MapErrorSwitches
                .MapErrorSwitchSource()
                .MapError(error =>
                    error switch
                    {
                        WholeErrorDenied when First => new[] { 1 },
                        _ => [2]
                    }
                ),
            5 => MapErrorSwitches
                .MapErrorSwitchSource()
                .MapError(error =>
                    error switch
                    {
                        WholeErrorDenied when First => new MapErrorBase(),
                        _ => throw Exception
                    }
                ),
            _ => MapErrorSwitches.MapErrorSwitchSource().MapError(_ => throw Exception)
        };
}

[Step]
public sealed partial record MapErrorStaticArm(MapErrorBase Payload, bool First)
{
    internal IStep<string> BuildFluent() => Execute();

    private IStep<string> Execute()
        => MapErrorSwitches
            .MapErrorSwitchSource()
            .MapError(error =>
                error switch
                {
                    WholeErrorDenied when First => new MapErrorBase(),
                    _ => Payload
                }
            );
}

[Step]
public sealed partial record MapErrorNullableSelector(int? Payload)
{
    internal IStep<string> BuildFluent() => Execute();

    private IStep<string> Execute() => MapErrorSwitches.MapErrorSwitchSource().MapError(_ => Payload!);
}

[Step]
public sealed partial record MapErrorAnonymousSwitch(bool UseDefault, bool First)
{
#pragma warning disable CS8603 // Both selectors intentionally return null on the unmatched arm.
    internal IStep<string> BuildFluent() => Execute();

    private IStep<string> Execute()
        => UseDefault
            ? MapErrorSwitches
                .MapErrorSwitchSource()
                .MapError(error =>
                    error switch
                    {
                        WholeErrorDenied when First => new { X = 1 },
                        _ => default
                    }
                )
            : MapErrorSwitches
                .MapErrorSwitchSource()
                .MapError(error =>
                    error switch
                    {
                        WholeErrorDenied when First => new { X = 1 },
                        _ => null
                    }
                );
#pragma warning restore CS8603
}
