using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public class DeclarationTests
{
    // A hand-written step, so the errors of a step that uses it are open.
    private const string Remote = """

        sealed class Remote : IStep<int>
        {
            private static readonly Plan<Remote, int> s_plan = new(
                PlanNode.LeafAsync<Remote, int>(
                    static (ref step, context) => step.Execute(context),
                    CallContract.Empty,
                    []));

            IPlan<int> IStep<int>.Plan => s_plan;

            private global::System.Threading.Tasks.ValueTask<Result<int>> Execute(StepContext context) => new(Ok(1));
        }
        """;

    [Fact]
    public void Compile_Should_ReportAnUnknownName_When_ACompositionCallsStepWithALambda()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;

            [Step]
            public sealed partial record Read
            {
                private IStep<int> Execute() => Step(() => 1);
            }
            """);
        var token = TestContext.Current.CancellationToken;

        // act
        var diagnostics = test.Run(allowAuthoredErrors: true).Output.GetDiagnostics(token);

        // assert
        var error = Assert.Single(diagnostics, diagnostic => diagnostic.Id == "CS0103");
        Assert.Equal("Step", error.Location.SourceTree!.GetText(token).ToString(error.Location.SourceSpan));
    }

    [Theory]
    [InlineData(false, "")]
    [InlineData(true, "")]
    [InlineData(true, "Numbers.Num(1)")]
    [InlineData(false, "new Num(1)")]
    [InlineData(true, "new Num(1)")]
    public async Task Inspect_Should_ReportOnlyTheBrokenDeclaration_When_APlanUsesTheStep(bool grouped, string call)
    {
        // arrange
        const string broken = "[Step] public sealed partial record Num(int N);";
        var caller =
            call.Length == 0
                ? ""
                : $$"""
                    [Step] public sealed partial record Read
                    {
                        private IStep<int> Execute() => {{call}};
                    }
                    """;
        var body = grouped
            ? $$"""
                public static partial class Numbers
                {
                    {{broken}}
                    {{caller}}
                }
                """
            : $"{broken}\n{caller}";
        var source = "using Foam;\n" + body;
        var test = new CompilationTest(source, withImplementationOutput: true);

        // act
        var run = test.Run();
        var issue = Assert.Single(await run.AnalyzeAsync());

        // assert
        Assert.Equal("FOAM102", issue.Id);
        Assert.Equal("Num", source.Substring(issue.Location.SourceSpan.Start, issue.Location.SourceSpan.Length));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Inspect_Should_KeepOnlyTheOriginalError_When_ACallerHandlesARejectedPlan(bool grouped)
    {
        // arrange
        const string broken = "[Step] public sealed partial record Num(int N);";
        var call = grouped ? "Numbers.Num(1)" : "new Num(1)";
        var declaration = grouped ? $"public static partial class Numbers {{ {broken} }}" : broken;
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            {{declaration}}

            [Step] public sealed partial record Read
            {
                private IStep<int> Execute() => {{call}};
            }

            [Step] public sealed partial record Recover
            {
                private IStep<int> Execute() => new Read().OrElse(_ => Ok(0));
            }
            """,
            withImplementationOutput: true);

        // act
        var run = test.Run();
        var issue = Assert.Single(await run.AnalyzeAsync());

        // assert
        Assert.Equal("FOAM102", issue.Id);
    }

    [Fact]
    public async Task Inspect_Should_ReportOnlyTheInvalidGroup_When_TheGroupIsNotPartial()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            public static class Numbers
            {
                [Step] public sealed partial record Num(int N);
            }
            """,
            withImplementationOutput: true);

        // act
        var run = test.Run();
        var issue = Assert.Single(await run.AnalyzeAsync());

        // assert
        Assert.Equal("FOAM101", issue.Id);
        Assert.Empty(run.Result.GeneratedSources);
    }

    [Fact]
    public async Task Inspect_Should_IgnoreForeignMarkers_When_OnlyOnePartIsAStep()
    {
        // arrange
        var test = new CompilationTest("using Foam; [Step] partial record Read;");
        test.Add(
            "class QueryAttribute : System.Attribute; [Query] partial record Read { private Foam.Result<int> Execute() => Foam.Flow.Ok(1); }",
            "Other.cs");

        // act
        var result = test.Run();

        // assert
        result.AssertValid();
        Assert.Single(result.Result.GeneratedSources);
        await result.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("MissingPartial", "[Step] record Missing;", "FOAM101")]
    [InlineData(
        "ReservedErrorName",
        "[Step] partial record Error { private Result<int> Execute() => Flow.Error(0); }",
        "FOAM107")]
    [InlineData(
        "ErrorParameter",
        "[Step] partial record Project(int Error) { private Result<int> Execute() => Flow.Error(Error); }",
        "FOAM107")]
    [InlineData(
        "ComposedErrorParameter",
        "[Step] partial record Project(int Error) { private IStep<int> Execute() => Ok(Error).Then(x => x < 0 ? Ok(x) : Flow.Error(new Rejected(x))); } record Rejected(int Value);",
        "FOAM107")]
    [InlineData(
        "ResultParameter",
        "[Step] partial record Check(int Result) { private Result<int> Execute() => Ok(Result); }",
        "FOAM107")]
    [InlineData(
        "ResultProperty",
        "[Step] partial record Check { public int Result => 1; private Result<int> Execute() => Ok(Result); }",
        "FOAM107")]
    [InlineData(
        "ComposedResultParameter",
        "[Step] partial record Check(int Result) { private IStep<int> Execute() => Ok(Result).Then(x => Ok(x)); }",
        "FOAM107")]
    [InlineData(
        "OpenErrorParameter",
        "[Step] partial record Check(int Error) { private IStep<int> Execute() => new Remote(); }" + Remote,
        "FOAM107")]
    [InlineData(
        "OpenComposedErrorParameter",
        "[Step] partial record Check(int Error) { private IStep<int> Execute() => Ok(Error).Then(x => new Remote()); }"
            + Remote,
        "FOAM107")]
    [InlineData(
        "PlanParameter",
        "[Step] partial record Check(int Plan) { private IStep<int> Execute() => Ok(Plan); }",
        "FOAM107")]
    [InlineData(
        "RunAsyncParameter",
        "[Step] partial record Check(int RunAsync) { private IStep<int> Execute() => Ok(RunAsync); }",
        "FOAM107")]
    [InlineData(
        "CaseCollision",
        "[Step] partial record Check(int Id, int id) { private Result<int> Execute() => Ok(Id); }",
        "FOAM106")]
    [InlineData("Class", "[Step] partial class Plain;", "FOAM101")]
    [InlineData("MissingExecute", "[Step] partial record NoBody;", "FOAM102")]
    [InlineData(
        "StaticExecute",
        "[Step] partial record Static { private static Result<int> Execute() => Ok(1); }",
        "FOAM102")]
    [InlineData(
        "HandlerParameter",
        "[Step] partial record Read { private IStep<int> Execute(int x) => Ok(x); }",
        "FOAM103")]
    [InlineData("UnknownCall", "[Step] partial record Bad { private IStep<int> Execute() => Missing(); }", "FOAM210")]
    [InlineData(
        "GenericLeaf",
        "[Step] partial record Bad<T>(T Item) { private Result<T> Execute() => Ok(Item); }",
        "FOAM505")]
    [InlineData(
        "IncorrectChildType",
        "[Step] partial record Bad<T>(IStep<int> Next) { private IStep<T> Execute() => Next.Map(_ => default(T)!); }",
        "FOAM505")]
    [InlineData(
        "GenericConstraint",
        "[Step] partial record Bad<T>(IStep<T> Next) where T : notnull { private IStep<T> Execute() => Next; }",
        "FOAM505")]
    [InlineData(
        "UnusedChild",
        "[Step] partial record Bad<T>(IStep<T> Next) { private IStep<T> Execute() => Ok(default(T)!); }",
        "FOAM506")]
    [InlineData(
        "RepeatedChild",
        "[Step] partial record Bad<T>(IStep<T> Next) { private IStep<T> Execute() => Next.OrElse(Next); }",
        "FOAM506")]
    [InlineData(
        "UnprovenPostcondition",
        "[Step] partial record Bad { [return: Ensures<int>] private IStep<int> Execute() => Ok(1); }",
        "FOAM402")]
    public async Task Inspect_Should_RejectInvalidDeclaration_When_ContractCannotBeGuaranteed(
        string caseName,
        string source,
        params string[] expectedIds)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;

            {{source}}
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(expectedIds, run.GeneratorDiagnostics.Select(issue => issue.Id).Order(StringComparer.Ordinal));
        await run.GetSnapshot(caseName).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("private Result<int> Execute() => Ok(Run(1)); private int Run(int attempt) => attempt;")]
    [InlineData("private Result<int> Execute() => Ok(RunAsync(1)); private int RunAsync(int attempt) => attempt;")]
    [InlineData("private IStep<int> Execute() => Ok(Run(1)); private static int Run(int attempt) => attempt;")]
    [InlineData(
        "private IStep<int> Execute() => Ok(RunAsync(1)); private static int RunAsync(int attempt) => attempt;")]
    [InlineData("private Result<int> Execute() => Ok(1); private void Run<T>(StepContext context) { }")]
    [InlineData("private Result<int> Execute() => Ok(1); private void RunAsync(in StepContext context) { }")]
    public async Task Analyze_Should_AllowAHelperMethod_When_ItDoesNotTakeTheEntrySignature(string members)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;

            [Step] partial record Check { {{members}} }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Theory]
    [InlineData("private int RunAsync(StepContext context) => 1;")]
    [InlineData("private int RunAsync;")]
    [InlineData("private sealed record RunAsync;")]
    public void Inspect_Should_ReportTheReservedName_When_AMemberTakesTheEntry(string member)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;

            [Step] partial record Check { {{member}} private Result<int> Execute() => Ok(1); }
            """);

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM107", diagnostic.Id);
        Assert.Contains("declares reserved member 'RunAsync'", diagnostic.GetMessage());
    }

    [Theory]
    [InlineData("partial record", "(int Error)", "", "()")]
    [InlineData("readonly partial record struct", "(int Error)", "", "()")]
    [InlineData("partial record", "", "public int Error => 1;", "()")]
    [InlineData("readonly partial record struct", "", "public int Error => 1;", "()")]
    [InlineData("partial record", "", "", "(int Error)")]
    [InlineData("readonly partial record struct", "", "", "(int Error)")]
    public async Task Analyze_Should_ReportOnlyTheReservedName_When_AFallibleStepDeclaresError(
        string kind,
        string inputs,
        string members,
        string parameters)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;

            [Step] {{kind}} Check{{inputs}}
            {
                {{members}}
                private Result<int> Execute{{parameters}} => Error(new Rejected(1));
            }

            record Rejected(int Id);
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Equal("FOAM107", Assert.Single(diagnostics).Id);
        Assert.Empty(run.Result.GeneratedSources);
    }

    [Theory]
    [InlineData("partial record", "(int Error)", "", "Ok(1).Then(x => x > 0 ? Ok(x) : Error(new Rejected(x)))")]
    [InlineData(
        "readonly partial record struct",
        "(int Error)",
        "",
        "Ok(1).Then(x => x > 0 ? Ok(x) : Error(new Rejected(x)))")]
    [InlineData("partial record", "(int Error)", "", "Ok(1).Then(x => x > 0 ? Ok(x) : Flow.Error(new Rejected(x)))")]
    [InlineData(
        "readonly partial record struct",
        "(int Error)",
        "",
        "Ok(1).Then(x => x > 0 ? Ok(x) : Flow.Error(new Rejected(x)))")]
    [InlineData(
        "partial record",
        "",
        "public int Error => 1;",
        "Ok(1).Then(x => x > 0 ? Ok(x) : Error(new Rejected(x)))")]
    [InlineData(
        "readonly partial record struct",
        "",
        "public int Error => 1;",
        "Ok(1).Then(x => x > 0 ? Ok(x) : Error(new Rejected(x)))")]
    public async Task Analyze_Should_ReportOnlyTheReservedName_When_AFallibleCompositionDeclaresError(
        string kind,
        string inputs,
        string members,
        string body)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;

            [Step] {{kind}} Check{{inputs}}
            {
                {{members}}
                private IStep<int> Execute() => {{body}};
            }

            record Rejected(int Id);
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Equal("FOAM107", Assert.Single(diagnostics).Id);
        // The authored call to the shadowed Error is itself invalid; a lambda in a record struct that captures the
        // positional parameter adds CS9111. Any other error, such as CS0102, is caused by generated code.
        string[] authoredErrorIds = ["CS0149", "CS1955", "CS9111"];
        var errorIds = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(diagnostic => diagnostic.Id);
        Assert.All(errorIds, id => Assert.Contains(id, authoredErrorIds));
        string[] allowedHintNames = ["Foam.RejectedPlan.Check.0.g.cs", "Foam.Root.Check.g.cs"];
        Assert.All(run.Result.GeneratedSources, source => Assert.Contains(source.HintName, allowedHintNames));
        Assert.DoesNotContain(
            run.Result.GeneratedSources,
            source => source.SourceText.ToString().Contains("ITypedStep", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("partial record", "(int Error)")]
    [InlineData("readonly partial record struct", "(int Error)")]
    [InlineData("partial record", "")]
    [InlineData("readonly partial record struct", "")]
    public async Task Analyze_Should_AllowTheName_When_TheStepCannotFail(string kind, string inputs)
    {
        // arrange
        var members = inputs.Length == 0 ? "public int Error => 1;" : "";
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;

            [Step] {{kind}} Check{{inputs}}
            {
                {{members}}
                private Result<int> Execute() => Ok(Error);
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Theory]
    [InlineData("Check(IStep<int> Next, string Error)", "private IStep<int> Execute() => Provide(Next, Error);")]
    [InlineData("Check(IStep<int> Error)", "private IStep<int> Execute() => Error;")]
    [InlineData("Check(IStep<int> Next)", "public int Error => 1; private IStep<int> Execute() => Next;")]
    [InlineData("Check(IStep<int> Next)", "public sealed record Error; private IStep<int> Execute() => Next;")]
    [InlineData("Error(IStep<int> Next)", "private IStep<int> Execute() => Next;")]
    [InlineData("Check(IStep<int> Next, int Error)", "private IStep<int> Execute() => Refuse(Error).Then(Next);")]
    [InlineData("Check<T>(IStep<T> Next, int Error)", "private IStep<T> Execute() => Refuse(Error).Then(Next);")]
    public async Task Analyze_Should_ReportOnlyTheReservedName_When_AWrapperDeclaresError(
        string declaration,
        string members)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            using static SExtensions;

            public record Rejected(int Id);

            public static partial class S
            {
                [Step] public partial record Refuse(int Id)
                {
                    private Result<Unit> Execute() => Flow.Error(new Rejected(Id));
                }
            }

            [Step] public partial record {{declaration}} { {{members}} }
            """);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal("FOAM107", issue.Id);
        Assert.Contains("declares reserved member 'Error'", issue.GetMessage());
        Assert.DoesNotContain(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("Check<T>(IStep<T> Next, string Error)", "private IStep<T> Execute() => Provide(Next, Error);")]
    [InlineData("Check<T>(IStep<T> Next)", "public int Error => 1; private IStep<T> Execute() => Next;")]
    public async Task Analyze_Should_AllowTheName_When_AGenericWrapperHasNoErrorOfItsOwn(
        string declaration,
        string members)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;

            [Step] public partial record {{declaration}} { {{members}} }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Fact]
    public async Task Inspect_Should_SuggestAValidWrapper_When_ExecuteRunsTheChildDirectly()
    {
        var invalid = new CompilationTest(
            """
            using Foam;
            using System.Threading.Tasks;

            [Step] public sealed partial record TrimTitle(IStep<string> Next)
            {
                private ValueTask<Result<string>> Execute(StepContext context) => Next.RunAsync(context);
            }
            """).Run();
        var diagnostic = Assert.Single(invalid.GeneratorDiagnostics);
        Assert.Equal("FOAM505", diagnostic.Id);
        var message = diagnostic.GetMessage();
        const string marker = "parameterless 'IStep<T> Execute()': '";
        var start = message.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0, message);
        var declaration = message[(start + marker.Length)..].Split("'.", 2, StringSplitOptions.None)[0];

        var repaired = new CompilationTest("using Foam;\n[Step] " + declaration).Run();

        repaired.AssertValid();
        Assert.Empty(await repaired.AnalyzeAsync());
    }

    [Theory]
    [InlineData("DefaultResult", "[Step] partial record Bad { private Result<int> Execute() => default; }", "FOAM301")]
    [InlineData(
        "ObjectError",
        "[Step] partial record Bad { private Result<int> Execute() => Error(new object()); }",
        "FOAM302")]
    [InlineData(
        "ForwardedResult",
        "[Step] partial record Bad { private Result<int> Execute() => Read(); "
            + "internal Result<int> Read() => Error(42); }",
        "FOAM301")]
    public async Task Analyze_Should_RejectReturnedOutcome_When_ContractCannotBeGuaranteed(
        string caseName,
        string source,
        string id)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;

            {{source}}
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal(id, Assert.Single(diagnostics).Id);
        await run.GetSnapshot(caseName, diagnostics: diagnostics)
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("[Step] record Read { private Result<int> Execute() => default; }", "FOAM101")]
    [InlineData("[Step] partial record Read { private IStep<int> Execute(int input) => default!; }", "FOAM103")]
    [InlineData("[Step] partial record Read<T> { private Result<T> Execute() => default; }", "FOAM505")]
    public async Task Analyze_Should_ReportOnlyTheDeclarationError_When_TheLeafCannotBeGenerated(
        string source,
        string id)
    {
        // arrange
        var test = new CompilationTest("using Foam; " + source);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal(id, Assert.Single(diagnostics).Id);
    }

    [Fact]
    public async Task Inspect_Should_IgnoreUnrelatedAttributes_When_ShortNamesMatch()
    {
        // arrange
        const string source = """
            class StepAttribute : System.Attribute;
            [Step] public record Thing;
            """;

        // act
        var run = new CompilationTest(source).Run();

        // assert
        run.AssertValid();
        Assert.Empty(run.Result.GeneratedSources);
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Inspect_Should_HandleAliases_When_RecordHasMultipleParts()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Leaf = Foam.StepAttribute;
            namespace Api;
            public static partial class Catalog
            {
                [Leaf] public readonly partial record struct Lookup;
            }
            """);
        test.Add(
            """
            using Foam;
            using static Foam.Flow;
            namespace Api;
            public record FailureA;
            public static partial class Catalog
            {
                public readonly partial record struct Lookup(int Id)
                {
                    private Result<int> Execute() => Id == 0 ? Error(new FailureA()) : Ok(Id);
                }
            }
            """,
            "Body.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var factory = Assert.Single(run.Output.GetTypeByMetadataName("Api.CatalogExtensions")!.GetMembers("Lookup"));
        Assert.Equal("Api.CatalogExtensions.Lookup(int)", factory.ToDisplayString());
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Link_Should_RejectCycles_When_RecordsDependOnEachOther()
    {
        // arrange
        const string source = """
            using Foam;
            [Step] partial record A { private IStep<int> Execute() => new B(); }
            [Step] partial record B { private IStep<int> Execute() => new A(); }
            """;

        // act
        var result = new CompilationTest(source).Run();

        // assert
        Assert.Equal(["FOAM203", "FOAM203"], result.GeneratorDiagnostics.Select(d => d.Id));
        Assert.Equal(["A", "B"], result.GeneratorDiagnostics.Select(issue => issue.Properties["foam.step"]).Order());
        Assert.DoesNotContain(
            result.Result.GeneratedSources,
            source => source.HintName.StartsWith("Foam.PlanNodes.", StringComparison.Ordinal));
        await result.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Link_Should_KeepErrorsSeparate_When_NamesAreQualified()
    {
        // arrange
        const string source = """
            using Foam;
            using static Foam.Flow;
            namespace A
            {
                public record NotFound;
                [Step] public partial record Load { private Result<int> Execute() => Error(new NotFound()); }
            }
            namespace B
            {
                public record Gone;
                [Step] public partial record Load { private Result<int> Execute() => Error(new Gone()); }
            }
            namespace App
            {
                [Step] public sealed partial record Read { private IStep<int> Execute() => new B.Load(); }
            }
            """;

        // act
        var result = new CompilationTest(source).Run();

        // assert
        result.AssertValid();
        var error = result.Output.GetTypeByMetadataName("App.Read+Error")!;
        Assert.Equal(
            ["B.Gone"],
            error.GetUnionCaseFactories().SelectMany(c => c.Parameters).Select(p => p.Type.ToDisplayString()));
        await result.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }
}
