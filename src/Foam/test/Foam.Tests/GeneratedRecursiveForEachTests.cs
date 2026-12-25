using System.Collections.Immutable;
using Foam.Testing;
using static Foam.Flow;

namespace Foam.Tests.GeneratedRecursiveForEach;

public sealed class GeneratedRecursiveForEachTests
{
    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 17)]
    public async Task RunAsync_Should_SumTheTree_When_ForEachVisitsChildren(bool hasChildren, int expected)
    {
        var branch = new Branch(2, hasChildren ? [new(3, [new(5, [])]), new(7, [])] : []);
        var step = new PriceBranch(branch);
        var plan = PriceBranch.Plan;
        var walk = plan.WithoutCompiledMethods();
        Assert.True(plan.Root.HasCompiledMethod);
        Assert.False(walk.Root.HasCompiledMethod);
        Assert.Contains("ForEach", plan.ToText());
        Assert.Contains("(recursive link)", plan.ToText());

        var compiled = await step.RunAsync(default);
        var walked = await StepRuntime.Default.ExecuteAsync(walk, step, default);

        Assert.Equal(expected, compiled.Value);
        Assert.Equal(compiled.Value, walked.Value);
    }

    [Theory]
    [InlineData(0, new int[0])]
    [InlineData(1, new[] { 1 })]
    [InlineData(5, new[] { 1, 2, 3, 4, 5 })]
    public async Task RunAsync_Should_MatchTheWalk_When_TheLoopBodyAlwaysRecurses(int depth, int[] expected)
    {
        var step = new VisitDepth(depth);
        var plan = VisitDepth.Plan;
        var walk = plan.WithoutCompiledMethods();
        Assert.True(plan.Root.HasCompiledMethod);
        Assert.False(walk.Root.HasCompiledMethod);
        Assert.Contains("ForEach", plan.ToText());
        Assert.Contains("(recursive link)", plan.ToText());

        var compiled = await step.RunAsync(default);
        var walked = await StepRuntime.Default.ExecuteAsync(walk, step, default);

        Assert.Equal(expected, compiled.Value.AsEnumerable());
        Assert.Equal(compiled.Value.AsEnumerable(), walked.Value.AsEnumerable());
    }
}

public sealed record Branch(int Cost, Branch[] Children);

[Step]
public sealed partial record PriceBranch(Branch Branch)
{
    private IStep<int> Execute()
        => Branch.Children.Length == 0
            ? Ok(Branch.Cost)
            : ForEach(Branch.Children, child => Steps.PriceBranch(child)).Map(prices => Branch.Cost + prices.Sum());
}

[Step]
public sealed partial record VisitDepth(int Depth)
{
    private IStep<ImmutableArray<int>> Execute()
        => ForEach(Depth > 0 ? new[] { Depth - 1 } : Array.Empty<int>(), child => Steps.VisitDepth(child))
            .Map(results =>
                results
                    .SelectMany(static row => row)
                    .Concat(Enumerable.Repeat(Depth, results.Length))
                    .ToImmutableArray()
            );
}
