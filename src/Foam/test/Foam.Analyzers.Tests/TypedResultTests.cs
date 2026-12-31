using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class TypedResultTests
{
    [Theory]
    [InlineData(", Denied => -1")]
    [InlineData("")]
    public void ExecuteAsync_Should_CheckExhaustivenessAcrossTheFlatCases(string lastArm)
    {
        var run = new CompilationTest(
            $$"""
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;

            public sealed record Project(int Id);
            public sealed record Missing(int Id);
            public readonly record struct Denied;

            [Step]
            public sealed partial record GetProject(int Id)
            {
                private Result<Project> Execute() => Id switch
                {
                    1 => Ok(new Project(Id)),
                    < 0 => Error(new Denied()),
                    _ => Error(new Missing(Id))
                };
            }

            public static class Caller
            {
                public static async Task<int> Classify(IStepExecutor executor, int id)
                {
                    var result = await executor.ExecuteAsync(new GetProject(id));
                    return result switch { Project project => project.Id, Missing => 0{{lastArm}} };
                }
            }
            """).Run();

        if (lastArm.Length != 0)
        {
            run.AssertValid();
        }
        else
        {
            Assert.Empty(run.GeneratorDiagnostics);
            var issue = Assert.Single(
                run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
                diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning);
            Assert.Equal("CS8509", issue.Id);
            Assert.Equal(DiagnosticSeverity.Warning, issue.Severity);
            Assert.Contains("Denied", issue.GetMessage());
        }
    }

    [Theory]
    [InlineData("int", false)]
    [InlineData("string", false)]
    [InlineData("int?", true)]
    [InlineData("string?", true)]
    public void ExecuteAsync_Should_RequireANullArm_When_TheValueIsNullable(string value, bool requiresNullArm)
    {
        var run = new CompilationTest(
            $$"""
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;

            public sealed record Missing;

            [Step]
            public sealed partial record Read
            {
                private Result<{{value}}> Execute() => Error(new Missing());
            }

            public static class Caller
            {
                public static async Task<int> Classify(IStepExecutor executor, int[] repeats)
                {
                    var count = 0;
                    foreach (var _ in repeats)
                    {
                        var result = await executor.ExecuteAsync(new Read());
                        count += result switch { Missing => 0, {{value.TrimEnd('?')}} => 1 };
                    }

                    return count;
                }
            }
            """).Run();

        Assert.Empty(run.GeneratorDiagnostics);
        var issues = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning)
            .ToArray();
        if (requiresNullArm)
        {
            Assert.Equal("CS8655", Assert.Single(issues).Id);
        }
        else
        {
            Assert.Empty(issues);
        }
    }

    [Fact]
    public void ExecuteAsync_Should_KeepAmbiguousResultTypesUntyped()
    {
        var run = new CompilationTest(
            """
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;

            public sealed record Missing;

            public static partial class S
            {
                [Step]
                public sealed partial record ReadMissing
                {
                    private Result<Missing?> Execute() => Error(new Missing());
                }

                [Step]
                public sealed partial record MaybeRead<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Child.Do(S.ReadMissing());
                }

                [Step]
                public sealed partial record Echo<T>(T Value)
                {
                    private T Execute() => Value;
                }
            }

            public static class Caller
            {
                public static ValueTask<Result<Missing?>> Read(IStepExecutor executor)
                    => executor.ExecuteAsync(S.ReadMissing());

                public static ValueTask<Result<Missing>> ReadGeneric(IStepExecutor executor)
                    => executor.ExecuteAsync(S.MaybeRead(Ok(new Missing())));

                public static ValueTask<S.Echo<int>.Result> ReadTotalGeneric(IStepExecutor executor)
                    => executor.ExecuteAsync(S.Echo(1));
            }
            """).Run();

        var collision = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM311", collision.Id);
        Assert.Equal(
            "Result<Missing?>",
            Assert
                .Single(run.Input.SyntaxTrees)
                .GetText(TestContext.Current.CancellationToken)
                .ToString(collision.Location.SourceSpan));
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(d => d.Severity >= DiagnosticSeverity.Warning));
        Assert.Null(run.Output.GetTypeByMetadataName("S+ReadMissing+Result"));
        Assert.Null(run.Output.GetTypeByMetadataName("S+MaybeRead`1+Result"));
        Assert.NotNull(run.Output.GetTypeByMetadataName("S+ReadMissing+Error"));
        Assert.NotNull(run.Output.GetTypeByMetadataName("S+MaybeRead`1+Error"));
        Assert.Null(run.Output.GetTypeByMetadataName("S+Echo`1+Error"));
    }

    [Theory]
    [InlineData(254, "byte", "byte")]
    [InlineData(255, "int", "byte")]
    public void Generate_Should_WidenTheResultTag_When_TheValueAddsTheCaseThatOverflowsAByte(
        int errorCount,
        string resultTag,
        string errorTag)
    {
        var errors = string.Concat(Enumerable.Range(1, errorCount).Select(i => $"public sealed record E{i};\n"));
        var arms = string.Join(",\n", Enumerable.Range(1, errorCount).Select(i => $"{i} => Error(new E{i}())"));
        var run = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;

            {{errors}}
            [Step]
            public sealed partial record Load(int Id)
            {
                private Result<int> Execute() => Id switch
                {
                    {{arms}},
                    _ => Ok(Id)
                };
            }
            """).Run();

        run.AssertValid();
        var source = run.GetSource("Foam.Leaf.Load");
        var result = source[source.IndexOf("struct Result", StringComparison.Ordinal)..];
        var error = source[source.IndexOf("struct Error", StringComparison.Ordinal)..];
        Assert.Contains(
            $"private readonly {resultTag} _tag;",
            result[..result.IndexOf("_case1", StringComparison.Ordinal)]);
        Assert.Contains(
            $"private readonly {errorTag} _tag;",
            error[..error.IndexOf("private Error(", StringComparison.Ordinal)]);
    }
}
