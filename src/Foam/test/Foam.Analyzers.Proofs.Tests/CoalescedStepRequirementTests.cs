using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class CoalescedStepRequirementTests
{
    private const string Library = """
        using Foam;
        using static Foam.Flow;
        namespace Library;

        public sealed class Ready;
        public sealed record Missing;
        public static partial class S
        {
            [Step] {{scope}}
            public sealed partial record Read({{input}} int Value)
            {
                {{result}}
                private Result<int> Execute() => Value == 0 ? Error(new Missing()) : Ok(Value);
            }

            [Step] {{scope}}
            public readonly partial record struct ReadValue({{input}} int Value)
            {
                {{result}}
                private Result<int> Execute() => Value == 0 ? Error(new Missing()) : Ok(Value);
            }
        }
        """;

    [Theory]
    [InlineData("input", false, "_ = executor.ExecuteAsync(step ?? plain);", "step")]
    [InlineData("input", true, "IStep<int> chosen = step ?? plain; _ = chosen;", "step")]
    [InlineData("scope", false, "_ = (value ?? plain).RunAsync(context);", "value")]
    [InlineData("scope", true, "IStep<int> Choose() => value ?? plain; _ = Choose();", "value")]
    [InlineData("result", false, "IStep<int>[] chosen = [step ?? plain]; _ = chosen;", "step")]
    [InlineData("result", true, "_ = executor.ExecuteAsync(step ?? other ?? plain);", "step|other")]
    [InlineData("result", true, "_ = executor.ExecuteAsync((IStep<int>?)step ?? plain);", "step")]
    [InlineData("result", false, "_ = executor.ExecuteAsync(step ?? (IStep<int>)new S.Read(2));", "step|new S.Read(2)")]
    [InlineData("input", false, "_ = executor.ExecuteAsync(step ?? new S.Read(2));", "step|new S.Read(2)")]
    [InlineData("input", true, "_ = (step ?? new S.Read(2)).RunAsync(context);", "step|new S.Read(2)")]
    [InlineData("scope", true, "_ = executor.ExecuteAsync(value ?? new S.ReadValue(2));", "value|new S.ReadValue(2)")]
    [InlineData("input", true, "IStep<int>? stored = null; stored ??= new S.Read(2);", "new S.Read(2)")]
    [InlineData("scope", false, "_ = executor.ExecuteAsync(step ??= new S.Read(2));", "step|new S.Read(2)")]
    [InlineData("result", true, "_ = executor.ExecuteAsync(value ??= new S.ReadValue(2));", "value|new S.ReadValue(2)")]
    [InlineData("result", true, "ITypedStep<int, S.Read.Result> typed = step ?? typedPlain; _ = typed;", "step")]
    public async Task Analyze_Should_ReportEachGuardedOperand_When_CoalescingMakesItRunnable(
        string requirement,
        bool imported,
        string body,
        string sites)
    {
        // arrange
        var test = CreateCaller(requirement, imported, body);
        var twin = CreateCaller("", imported, body);

        // act
        var issues = await AnalyzeAsync(test);
        var plain = await AnalyzeAsync(twin);

        // assert
        Assert.Empty(plain);
        var expected = sites.Split('|').Select(static site => ("FOAM410", site));
        Assert.Equal(
            expected,
            issues
                .OrderBy(static issue => issue.Location.SourceSpan.Start)
                .Select(static issue => (issue.Id, Span(issue))));
    }

    [Theory]
    [InlineData("input", false)]
    [InlineData("scope", true)]
    [InlineData("result", true)]
    public async Task Generate_Should_NotReportFoam410_When_TheCompositionRejectsCoalescing(
        string requirement,
        bool imported)
    {
        // arrange
        var test = Create(
            requirement,
            imported,
            """
            using Foam;
            using Library;
            using static Foam.Flow;

            [Step] public sealed partial record Job(int Id)
            {
                private static readonly S.Read? Stored = new(1);
                private IStep<int> Execute() => Stored ?? (IStep<int>)Ok(Id);
            }
            """);

        // act
        var issues = await test.Run(allowAuthoredErrors: true).AnalyzeAsync();

        // assert
        Assert.Equal(["FOAM201", "FOAM205"], issues.Select(static issue => issue.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_NotReportFoam410_When_CoalescingKeepsTheConcreteType(bool imported)
    {
        // arrange
        var test = CreateCaller("input", imported, "step ??= new S.Read(2); _ = step ?? new S.Read(3);");

        // act
        var issues = await AnalyzeAsync(test);

        // assert
        Assert.Empty(issues);
    }

    private static async Task<IReadOnlyList<Diagnostic>> AnalyzeAsync(CompilationTest test)
    {
        var run = test.Run();
        run.AssertValid();
        return await run.AnalyzeAsync();
    }

    private static string Span(Diagnostic diagnostic)
        => diagnostic
            .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(diagnostic.Location.SourceSpan);

    private static CompilationTest CreateCaller(string requirement, bool imported, string body)
        => Create(
            requirement,
            imported,
            $$"""
            using Foam;
            using Library;

            public static class Caller
            {
                public static void Run(
                    IStepExecutor executor,
                    StepContext context,
                    S.Read? step,
                    S.Read? other,
                    S.ReadValue? value,
                    IStep<int> plain,
                    ITypedStep<int, S.Read.Result> typedPlain)
                {
                    {{body}}
                }
            }
            """);

    private static CompilationTest Create(string requirement, bool imported, string body)
    {
        var library = Library
            .Replace("{{input}}", requirement == "input" ? "[Requires<Ready>]" : "", StringComparison.Ordinal)
            .Replace("{{scope}}", requirement == "scope" ? "[Requires<Ready>]" : "", StringComparison.Ordinal)
            .Replace(
                "{{result}}",
                requirement == "result" ? "[return: Requires<Ready>]" : "",
                StringComparison.Ordinal);
        if (imported)
        {
            var reference = new CompilationTest(library, "Library").Run().EmitReference();
            return new CompilationTest(body, reference: reference);
        }

        var test = new CompilationTest(library);
        test.Add(body, "Caller.cs");
        return test;
    }
}
