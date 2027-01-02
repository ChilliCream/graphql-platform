namespace Foam.Analyzers.Tests;

/// <summary>
/// Roslyn fails when it analyzes the pattern of these conditions, and the next compositions that the process generates
/// can then fail too. The collection runs after the parallel ones, so a failure here breaks no other test.
/// </summary>
[CollectionDefinition(nameof(UnbindableConditionTests), DisableParallelization = true)]
public sealed class UnbindableConditionCollection;

[Collection(nameof(UnbindableConditionTests))]
public sealed class UnbindableConditionTests
{
    private const string Pattern = "D is ValueTuple<int, int> and object and (7, 1)";

    [Theory]
    [InlineData(Pattern)]
    [InlineData($"D.N > 3 && {Pattern}")]
    [InlineData($"Equals({Pattern}, true)")]
    [InlineData($"({Pattern}) == true")]
    [InlineData($"(D.N > 1 ? {Pattern} : false)")]
    public void Generate_Should_ReportTheComposition_When_RoslynCannotAnalyzeItsCondition(string condition)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System;
            using Foam;
            [System.Runtime.CompilerServices.Union]
            public struct Either
            {
                public int N;
                public Either(object value) => N = 5;
                public Either(int value) => N = value;
                public object Value => (7, 1);
                public bool HasValue => true;
                public bool TryGetValue(out object value) { value = (7, 1); return true; }
            }
            public static partial class S
            {
                [Step] public partial record Give<T>(T Value) { private T Execute() => Value; }
                [Step] public partial record Take(int Value) { private int Execute() => Value; }
            }
            [Step] public partial record Composition
            {
                private IStep<int> Execute()
                    => S.Give(new Either(4)).Then(D => {{condition}} ? S.Take(1) : S.Take(2));
            }
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM201", Assert.Single(run.GeneratorDiagnostics).Id);
    }
}
