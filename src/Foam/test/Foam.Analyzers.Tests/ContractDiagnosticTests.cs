namespace Foam.Analyzers.Tests;

public sealed class ContractDiagnosticTests
{
    [Theory]
    [InlineData("new Load(Id).OrElse(failure => failure switch { Absent => Ok(0), _ => failure })")]
    [InlineData(
        "(from value in new Load(Id) select value).OrElse(failure => failure switch { Absent => Ok(0), _ => failure })")]
    [InlineData(
        "new Load(Id).Then(value => Ok(value)).OrElse(failure => failure switch { Absent => Ok(0), _ => failure })")]
    public void Report_Should_MapTheAuthoredPattern_When_TheHandlerCannotRun(string expression)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            using static Foam.Flow;
            namespace App;
            public record Busy;
            public record Missing;
            public record Absent;
            [Step] public partial record Load(int Id)
            {
                private Result<int> Execute() => Id == 0 ? Error(new Busy()) : Error(new Missing());
            }
            [Step] public partial record Run(int Id)
            {
                private IStep<int> Execute() => {{expression}};
            }
            """);

        // act
        var run = test.Run();
        var diagnostic = Assert.Single(run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            static issue => issue.Id == "CS8121");

        // assert
        var span = diagnostic.Location.GetMappedLineSpan();
        Assert.Equal("Steps.cs", span.Path);
        var text = run.Input.SyntaxTrees.Single().GetText(TestContext.Current.CancellationToken);
        var line = text.Lines[span.StartLinePosition.Line].ToString();
        Assert.StartsWith("Absent =>", line[span.StartLinePosition.Character..], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Ok(0).Finally(new Release(Flag))", "new Release(Flag)", "App.Busy, App.Missing")]
    [InlineData(
        "Using(Ok(Flag), value => Ok(value), value => new Release(\n    value))",
        "new Release(value)",
        "App.Busy, App.Missing")]
    [InlineData("Ok(0).Finally(new Opaque())", "new Opaque()", "unknown")]
    public void Report_Should_NameTheCleanupAndActualErrors_When_ReleaseCanFail(string expression, string cleanup, string errors)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            using static Foam.Flow;
            namespace App;
            public record Busy;
            public record Missing;
            public sealed class Opaque : IStep<Unit>
            {
                private static readonly Plan<Opaque, Unit> s_plan = new(
                    PlanNode.LeafAsync<Opaque, Unit>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<Unit> IStep<Unit>.Plan => s_plan;

                private System.Threading.Tasks.ValueTask<Result<Unit>> Execute(StepContext context)
                    => throw new System.NotImplementedException();
            }
            [Step] public partial record Release(bool Flag)
            {
                private Result<Unit> Execute() => Flag ? Error(new Busy()) : Error(new Missing());
            }
            [Step] public partial record Run(bool Flag)
            {
                private IStep<{{(expression.StartsWith("Using", StringComparison.Ordinal) ? "bool" : "int")}}> Execute() => {{expression}};
            }
            """);

        // act
        var diagnostic = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        Assert.Equal("FOAM503", diagnostic.Id);
        Assert.Equal($"Cleanup '{cleanup}' in 'Run' is fallible. Its error set is '{errors}'. "
            + "Use an infallible Unit cleanup step for release. Do not put fallible commit work in cleanup."
            + DiagnosticMessages.Docs("FOAM503"), diagnostic.GetMessage());
        Assert.Equal("App.Run", diagnostic.Properties["foam.step"]);
        Assert.Equal("", diagnostic.Properties["foam.fix"]);
    }

    [Theory]
    [InlineData("[return: Ensures<Proof>]", "int Value", "Ok(Value)", "the result", "")]
    [InlineData("", "[Ensures<Proof>] int Value", "from item in Ok(Value) select item", "Value", "Value")]
    public void Report_Should_NameTheValueAndFact_When_ThePostconditionIsUnproven(
        string annotation, string input, string expression, string value, string property)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            using static Foam.Flow;
            namespace App;
            public record Proof;
            [Step] public partial record Run({{input}})
            {
                {{annotation}} private IStep<int> Execute() => {{expression}};
            }
            """);

        // act
        var diagnostic = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        Assert.Equal("FOAM402", diagnostic.Id);
        var path = input == "int Value" ? "Ok(Value)" : "select item";
        Assert.Equal($"'Run' does not establish 'Proof' on '{value}'. The successful path '{path} at line 7' lacks that fact. Establish 'Proof' on '{value}' before returning success on that path. "
            + "Do not add another Ensures annotation to stand in for a check." + DiagnosticMessages.Docs("FOAM402"), diagnostic.GetMessage());
        Assert.Equal("App.Run", diagnostic.Properties["foam.step"]);
        Assert.Equal("global::App.Proof", diagnostic.Properties["foam.fact"]);
        Assert.Equal(property, diagnostic.Properties["foam.input"]);
        Assert.Equal("", diagnostic.Properties["foam.fix"]);
    }

    [Fact]
    public void Report_Should_NameTheScopedCall_When_OnlyItsSiblingEntersTheScope()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using static Foam.Flow;
            namespace App;
            public static partial class S
            {
                [Step] public partial record Gate(IStep<int> Next)
                {
                    private IStep<int> Execute() => Next;
                }
                [Step, Requires<Gate>] public partial record Read(int Id)
                {
                    private Result<int> Execute() => Ok(Id);
                }
            }
            [Step] public partial record Run(int Id)
            {
                private IStep<int> Execute() => Id == 0 ? S.Gate(S.Read(Id)) : S.Read(Id);
            }
            """);

        // act
        var diagnostic = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        Assert.Equal("FOAM501", diagnostic.Id);
        Assert.Equal(
            "'S.Read(Id)' requires enclosing scope 'Gate'. The path 'S.Read(Id) at line 17' does not enter that scope. Place the call inside the required scope: 'global::App.S.Gate(S.Read(Id))'."
                + DiagnosticMessages.Docs("FOAM501"),
            diagnostic.GetMessage());
        Assert.Equal("App.S.Read", diagnostic.Properties["foam.step"]);
        Assert.Equal("global::App.S.Gate", diagnostic.Properties["foam.fact"]);
        Assert.Equal("global::App.S.Gate(S.Read(Id))", diagnostic.Properties["foam.fix"]);
    }

    [Theory]
    [InlineData("Ok(1)", true)]
    [InlineData("Child.Then(_ => Child)", false)]
    public void Report_Should_NameTheChild_When_TheWrapperCannotGuaranteeOneExecution(string expression, bool skipsChild)
    {
        // arrange
        var diagnostic = RunWrapper(expression, "FOAM506");

        // act
        var message = diagnostic.GetMessage();

        // assert
        var found = skipsChild ? "A successful path runs it '0' times. " : "";
        Assert.Equal("Wrapper 'Run' does not run child 'Child' exactly once on every successful path. " + found
            + "Run the original child 'Child' once on each successful path. Do not replace the child with a synthetic Ok."
            + DiagnosticMessages.Docs("FOAM506"), message);
        Assert.Equal("App.Run", diagnostic.Properties["foam.step"]);
        Assert.Equal("Child", diagnostic.Properties["foam.input"]);
        Assert.Equal("", diagnostic.Properties["foam.fix"]);
    }

    [Theory]
    [InlineData("Child.OrElse(failure => failure switch { Missing => failure, _ => Ok(2) })", "OrElse")]
    [InlineData("Child.MapError(failure => failure switch { Missing => failure, _ => new Invalid() })", "MapError")]
    public void Report_Should_MoveRecoveryToTheCaller_When_TheChildErrorsAreOpen(string expression, string handler)
    {
        // arrange
        var diagnostic = RunWrapper(expression, "FOAM507");

        // act
        var message = diagnostic.GetMessage();

        // assert
        Assert.Equal($"Recovery '{handler}' in 'Run' handles errors from child 'Child'. The child's error set is open inside the wrapper. "
            + "Handle every error, or name error types without a condition and end with '_ => error'. "
            + "Otherwise handle the error after calling 'Run', where the child's errors are known." + DiagnosticMessages.Docs("FOAM507"), message);
        Assert.Equal("App.Run", diagnostic.Properties["foam.step"]);
        Assert.Equal("Child", diagnostic.Properties["foam.input"]);
        Assert.Equal("", diagnostic.Properties["foam.fix"]);
    }

    private static Microsoft.CodeAnalysis.Diagnostic RunWrapper(string expression, string id)
        => Assert.Single(new CompilationTest($$"""
            using Foam;
            using static Foam.Flow;
            namespace App;
            public record Missing;
            public record Invalid;
            [Step] public partial record Run(IStep<int> Child)
            {
                private IStep<int> Execute() => {{expression}};
            }
            """).Run().GeneratorDiagnostics, d => d.Id == id);

    [Theory]
    [InlineData("int", "42", "int")]
    [InlineData("string", "\"handle\"", "string")]
    [InlineData("Handle", "new Handle()", "Handle")]
    [InlineData("int?", "1", "int")]
    public async Task Report_Should_NameTheAcquisition_When_UsingNeedsAnExplicitRelease(string type, string value, string resource)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            using static Foam.Flow;
            namespace App;
            public record Handle;
            [Step] public partial record Open
            {
                private Result<{{type}}> Execute() => Ok<{{type}}>({{value}});
            }
            [Step] public partial record Run
            {
                private IStep<int> Execute() => Using(body: item => Ok(1), acquire: new Open());
            }
            """);

        // act
        var diagnostic = Assert.Single(await test.Run().AnalyzeAsync());

        // assert
        Assert.Equal("FOAM504", diagnostic.Id);
        Assert.Equal(
            "'Run' does not release resource 'new Open()' in Using. "
                + $"'{resource}' implements neither IDisposable nor IAsyncDisposable. "
                + $"Declare an infallible 'Result<Unit>' leaf that releases '{resource}'. Supply its call as the third argument to Using."
                + DiagnosticMessages.Docs("FOAM504"),
            diagnostic.GetMessage());
        Assert.Equal("App.Run", diagnostic.Properties["foam.step"]);
        Assert.Equal("", diagnostic.Properties["foam.fix"]);
    }
}
