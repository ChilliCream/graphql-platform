using Foam.Testing;
using Foam.Tests.FixedExecution;
using static Foam.Flow;

namespace Foam.Tests;

public sealed class OkStepTests
{
    [Theory]
    [InlineData(1, true, 1)]
    [InlineData(1, false, 1)]
    [InlineData(-1, true, null)]
    [InlineData(-1, false, null)]
    [InlineData(0, true, null)]
    [InlineData(0, false, 17)]
    public async Task RunAsync_Should_TakeTheSelectedOutcome_When_AnArmReturnsOrWrapsAStep(
        int value,
        bool wrap,
        int? expected)
    {
        // arrange
        var probe = new ExecutionProbe();
        var step = new ReadOkBranch(value, wrap, probe);
        var plan = ReadOkBranch.Plan;

        // act
        var compiled = await StepRuntime.Default.RunAsync(plan, step, default);
        var walked = await StepRuntime.Default.RunAsync(plan.WithoutCompiledMethods(), step, default);

        // assert
        Assert.True(plan.Root.HasCompiledMethod);
        Assert.Equal((expected.HasValue, expected.HasValue), (compiled.IsOk, walked.IsOk));
        if (expected is int success)
        {
            Assert.Equal((success, success), (compiled.Value, walked.Value));
        }
        else
        {
            Assert.Same(probe.Error, compiled.Error.Value);
            Assert.Same(probe.Error, walked.Error.Value);
        }
    }

    [Fact]
    public void Ok_Should_RejectAnUncomposedStep_When_TheRuntimeOverloadIsInvokedDirectly()
    {
        // arrange
        var overload = typeof(Flow)
            .GetMethods()
            .Single(static method => method.Name == nameof(Ok) && method.GetGenericArguments().Length == 2);
        var method = overload.MakeGenericMethod(typeof(int), typeof(Never));
        var ok = method.CreateDelegate<Func<IRunnable<int, Never>, Result<int>>>();
        var step = (IStep<int>)new FixedAlternate(1, new ExecutionProbe());

        // act
        var error = Assert.Throws<InvalidOperationException>(() => ok(step));

        // assert
        Assert.Equal("Ok(step) runs a step only inside a composition.", error.Message);
    }

    [Fact]
    public void Convert_Should_RejectAnUncomposedStep_When_TheGeneratedOperatorIsInvokedDirectly()
    {
        // arrange
        var step = new FixedAlternate(1, new ExecutionProbe());
        var method = typeof(FixedAlternate).GetMethod("op_Implicit", [typeof(FixedAlternate)])!;
        var convert = method.CreateDelegate<Func<FixedAlternate, Result<int>>>();

        // act
        var error = Assert.Throws<InvalidOperationException>(() => convert(step));

        // assert
        Assert.Equal("Ok(step) runs a step only inside a composition.", error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ok_Should_KeepTheValueNull_When_TheTypeArgumentIsWritten(bool useDefault)
    {
        // arrange
        var result = useDefault ? Ok<string?>(default) : Ok<string?>(null);

        // act
        var value = result.Value;

        // assert
        Assert.Null(value);
    }
}
