using System.Reflection;
using static Foam.Flow;

namespace Foam.Tests;

public sealed class OperatorPlanAllocationTests(ITestOutputHelper output)
{
    private const int Iterations = 4096;

    [Theory]
    [InlineData("Map")]
    [InlineData("Then")]
    [InlineData("Do")]
    [InlineData("Finally")]
    [InlineData("Provide")]
    [InlineData("Provide cancellation")]
    [InlineData("Using dispose", "CreateDisposePlan")]
    [InlineData("Using release", "CreateReleasePlan")]
    [InlineData("OrElse handler")]
    [InlineData("OrElse fallback")]
    [InlineData("MapError")]
    public void RunAsync_Should_AllocateLessThanBuildingAPlan_When_RerunningAPrebuiltOperator(
        string operation,
        string factoryName = "CreatePlan")
    {
        // arrange
        IStep<int> source = Ok(42);
        IStep<int> failed = (Result<int>)Error("source");
        IStep<Unit> cleanup = Ok();
        using var tokenSource = new CancellationTokenSource();
        using var resource = new MemoryStream();
        var step = operation switch
        {
            "Map" => source.Map(static value => value),
            "Then" => source.Then(_ => source),
            "Do" => source.Do(_ => cleanup),
            "Finally" => source.Finally(cleanup),
            "Provide" => Provide(source, 42),
            "Provide cancellation" => Provide(source, tokenSource.Token, static () => Error("canceled")),
            "Using dispose" => Using(Ok(resource), _ => source),
            "Using release" => Using(source, _ => source, _ => cleanup),
            "OrElse handler" => failed.OrElse(_ => source),
            "OrElse fallback" => failed.OrElse(source),
            "MapError" => failed.MapError(static _ => "mapped"),
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
        var factory = step.GetType().GetMethod(factoryName, BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(factory);
        var buildPlan = factory.CreateDelegate<Func<object>>();
        var expectedSuccess = operation != "MapError";

        // act
        var runBytes = Allocations.MeasureSmallestRound(() => RunInline(step).IsOk == expectedSuccess, Iterations);
        var buildBytes = Allocations.MeasureSmallestRound(() => buildPlan() is not null, Iterations);

        // assert
        var allocation =
            $"{operation}: {runBytes / (double)Iterations:F2} B/rerun, {buildBytes / (double)Iterations:F2} B/build.";
        output.WriteLine(allocation);
        Assert.True(runBytes < buildBytes, allocation);
    }

    private static Result<int> RunInline(IStep<int> step)
    {
        var pending = step.RunAsync(default);
        Assert.True(pending.IsCompletedSuccessfully);
        return pending.Result;
    }
}
