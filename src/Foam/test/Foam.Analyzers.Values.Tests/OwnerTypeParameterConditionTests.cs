using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class OwnerTypeParameterConditionTests
{
    private const string Leaves = """
        using System.Threading.Tasks;
        using Foam;
        namespace Library;

        public static partial class S
        {
            [Step]
            public partial record Same<T>(T Value)
            {
                private ValueTask<T> Execute() => new(Value);
            }

            [Step]
            public partial record Write<T>([Requires(nameof(T))] int Value, T Tag)
            {
                private int Execute() => 7;
            }

            [Step]
            public partial record CheckInt([Proves<int>] int Value)
            {
                private void Execute() { }
            }

            [Step]
            public partial record CheckString([Proves<string>] int Value)
            {
                private void Execute() { }
            }

            [Step]
            public partial record CheckSame([Proves<Same<int>>] int Value)
            {
                private void Execute() { }
            }
        }
        """;

    [Theory]
    [InlineData(false, "ForEach(new[] { 1 }, l => Write(Value, l))", "Write(Value, l)", "Int32")]
    [InlineData(true, "ParallelForEach(new[] { 1 }, l => Write(Value, l))", "Write(Value, l)", "Int32")]
    [InlineData(
        true,
        "ForEach(new[] { 1 }, l => Write(Value, Same(l)))",
        "Write(Value, Same(l))",
        "Same<System.Int32>")]
    public async Task Analyze_Should_RejectTheCall_When_OnlyTheOwnerTypeHasProof(
        bool referenced,
        string body,
        string call,
        string condition)
    {
        // arrange
        var library = referenced ? new CompilationTest(Leaves, "Library").Run() : null;
        var test = CreateConsumer(body, "[Requires(nameof(T))] ", library?.EmitReference());
        if (library is null)
        {
            test.Add(Leaves, "Leaves.cs");
        }

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var issues = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues, static issue => issue.Severity == DiagnosticSeverity.Error);
        Assert.Equal("FOAM401", issue.Id);
        Assert.Contains($"'{call}' requires '{condition}'", issue.GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Analyze_Should_RejectTheOwner_When_OnlyTheInnerTypeHasProof()
    {
        // arrange
        var test = CreateConsumer(
            "CheckInt(Value)",
            "[Requires(nameof(T))] ",
            null,
            """

            [Step]
            public partial record Read(int Value)
            {
                private IStep<string> Execute()
                    => CheckInt(Value).Then(_ => new Gen<string>(Ok("owner"), Value));
            }
            """);
        test.Add(Leaves, "Leaves.cs");

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var issues = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues, static issue => issue.Severity == DiagnosticSeverity.Error);
        Assert.Equal("FOAM401", issue.Id);
        Assert.Contains(
            "'new Gen<string>(Ok(\"owner\"), Value)' requires 'String'",
            issue.GetMessage(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Execute_Should_RunTheStep_When_TheProofMatchesTheInferredType()
    {
        // arrange
        var test = CreateConsumer(
            "CheckInt(Value).Then(_ => Write(Value, 1))",
            "",
            null,
            """

            [Step]
            public partial record Read
            {
                private IStep<int> Execute()
                    => Ok(7).Then(number => new Gen<string>(Ok("owner"), number)).Map(value => value.Length);
            }
            """);
        test.Add(
            Leaves
                .Replace("Write<T>", "Write<U>", StringComparison.Ordinal)
                .Replace("nameof(T)", "nameof(U)", StringComparison.Ordinal)
                .Replace("T Tag", "U Tag", StringComparison.Ordinal),
            "Leaves.cs");

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        Assert.Empty(await run.AnalyzeAsync());
        await GenericCompositionTests.AssertRunsAsync(run, 5);
    }

    private static CompilationTest CreateConsumer(
        string body,
        string requirement,
        MetadataReference? reference,
        string tail = "")
        => new(
            $$"""
            using Foam;
            using static Foam.Flow;
            using static Library.SExtensions;

            [Step]
            public partial record Gen<T>(IStep<T> Child, {{requirement}}int Value)
            {
                private IStep<T> Execute() => Child.Then(kept => {{body}}.Map(_ => kept));
            }
            {{tail}}
            """,
            reference: reference,
            withTesting: true);
}
