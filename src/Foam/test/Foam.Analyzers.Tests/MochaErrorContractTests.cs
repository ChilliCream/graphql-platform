using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public class MochaErrorContractTests
{
    private const string Usings = """
        using System.Threading.Tasks;
        using Foam;
        using Mocha.Mediator;
        using static Foam.Flow;

        namespace Demo;
        public static partial class S { }
        """;

    private const string Load = """
        public record Missing;
        public static partial class S
        {
            [Step] public partial record Load
            {
                private Result<int> Execute() => Error(new Missing());
            }
        }
        """;

    private const string Handwritten = """
        public sealed record Handwritten : IStep<int>
        {
            private static readonly Plan<Handwritten, int> s_plan = new(
                PlanNode.LeafAsync<Handwritten, int>(
                    static (ref step, context) => step.Execute(context),
                    CallContract.Empty,
                    []));

            IPlan<int> IStep<int>.Plan => s_plan;

            private ValueTask<Result<int>> Execute(StepContext context) => new(Error(new Missing()));
        }
        public static partial class S
        {
            [Step] public partial record Intermediate
            {
                private IStep<int> Execute() => new Handwritten();
            }
        }
        """;

    [Theory]
    [InlineData("new Handwritten()")]
    [InlineData("S.Intermediate()")]
    public async Task Generate_Should_ReportFOAM601_When_AMessageRunsAHandwrittenStep(string call)
    {
        // arrange
        var source = $$"""
            {{Usings}}
            {{Load}}
            {{Handwritten}}
            [Step] public partial record Read : IQuery<Read.Result>
            {
                private IStep<int> Execute() => {{call}};
            }
            """;

        // act
        var rejected = new CompilationTest(source, withMocha: true).Run();
        var repaired = new CompilationTest(
            source.Replace($"=> {call};", $"=> {call}.OrElse(_ => Ok(1));"),
            withMocha: true).Run();

        // assert
        var issue = Assert.Single(await rejected.AnalyzeAsync());
        Assert.Equal("FOAM601", issue.Id);
        Assert.Contains("Foam cannot determine every error type that Execute can return.", issue.GetMessage());
        Assert.Contains(
            $"Handle every error of '{call}' with OrElse or MapError, or call a step with known errors.",
            issue.GetMessage());
        Assert.Null(rejected.Output.GetTypeByMetadataName("Demo.Read+Handler"));
        var intermediate = rejected.Output.GetTypeByMetadataName("Demo.S+Intermediate")!;
        Assert.Contains(
            intermediate.Interfaces,
            i => i.Name == "IStep" && i.Arity == 1 && i.TypeArguments[0].SpecialType == SpecialType.System_Int32);
        repaired.AssertValid();
        Assert.Empty(await repaired.AnalyzeAsync());
        Assert.NotNull(repaired.Output.GetTypeByMetadataName("Demo.Read+Handler"));
    }

    [Fact]
    public async Task Generate_Should_EmitTheHandler_When_ARecoveryMapsEveryUnknownError()
    {
        // arrange
        var source = RecoverySource("_ => new Gone()");

        // act
        var run = new CompilationTest(source, withMocha: true).Run();
        var repaired = new CompilationTest(
            source.Replace("=> new Recovery();", "=> new Recovery().OrElse(_ => Ok(1));"),
            withMocha: true).Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        var recovery = run.Output.GetTypeByMetadataName("Demo.Recovery")!;
        var contract = Assert.Single(recovery.GetAttributes(), a => a.AttributeClass?.Name == "StepContractAttribute");
        Assert.DoesNotContain(contract.NamedArguments, argument => argument.Key == "HasOpenErrors");
        var error = Assert.Single(Assert.Single(contract.ConstructorArguments).Values);
        Assert.Equal("Demo.Gone", error.Value?.ToString());
        Assert.Contains(
            recovery.Interfaces,
            i =>
                i.Name == "IStep"
                && i.Arity == 2
                && i.TypeArguments[0].SpecialType == SpecialType.System_Int32
                && i.TypeArguments[1].ToDisplayString() == "Demo.Recovery.Error");
        Assert.NotNull(run.Output.GetTypeByMetadataName("Demo.Read+Handler"));
        repaired.AssertValid();
        Assert.Empty(await repaired.AnalyzeAsync());
    }

    [Fact]
    public async Task Generate_Should_ReportOnlyFOAM310_When_ACalleeHasOnlyTypedArmsForUnknownErrors()
    {
        // arrange
        var source = RecoverySource("error => error switch { Missing => new Gone() }");

        // act
        var run = new CompilationTest(source, withMocha: true).Run();

        // assert
        var issue = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal("FOAM310", issue.Id);
        Assert.Contains("'S.Intermediate()' can fail with errors that Foam does not know.", issue.GetMessage());
        Assert.DoesNotContain(
            run.Result.GeneratedSources,
            source => source.HintName == "Foam.PlanNodes.Demo.Recovery.0.g.cs");
        Assert.Null(run.Output.GetTypeByMetadataName("Demo.Read+Handler"));
        var recovery = run.Output.GetTypeByMetadataName("Demo.Recovery")!;
        var contract = Assert.Single(recovery.GetAttributes(), a => a.AttributeClass?.Name == "StepContractAttribute");
        Assert.Contains(
            contract.NamedArguments,
            argument => argument.Key == "HasOpenErrors" && argument.Value.Value is true);
    }

    [Fact]
    public async Task Generate_Should_GuideTowardConcreteErrorTypes_When_AMapErrorArmReturnsObject()
    {
        // arrange
        var source = $$"""
            {{Usings}}
            {{Load}}
            public record Gone;
            [Step] public partial record Read : IQuery<Read.Result>
            {
                private IStep<int> Execute() => S.Load().MapError(error => error switch { _ => (object)new Gone() });
            }
            """;

        // act
        var rejected = new CompilationTest(source, withMocha: true).Run();
        var repaired = new CompilationTest(source.Replace("(object)new Gone()", "new Gone()"), withMocha: true).Run();

        // assert
        var issue = Assert.Single(await rejected.AnalyzeAsync());
        Assert.Equal("FOAM601", issue.Id);
        Assert.Contains("Return concrete error types from MapError arms. See", issue.GetMessage());
        Assert.DoesNotContain("Compose steps with known error contracts", issue.GetMessage());
        repaired.AssertValid();
        Assert.Empty(await repaired.AnalyzeAsync());
    }

    [Theory]
    [InlineData("new Broken()")]
    [InlineData("new Indirect()")]
    public async Task Generate_Should_ReportOnlyFOAM101_When_AMessageCallsAnInvalidDeclaration(string call)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            {{Usings}}
            [Step] public sealed record Broken
            {
                private Result<int> Execute() => Ok(1);
            }
            [Step] public partial record Indirect
            {
                private IStep<int> Execute() => new Broken();
            }
            [Step] public partial record Read : IQuery<Read.Result>
            {
                private IStep<int> Execute() => {{call}};
            }
            """,
            withMocha: true);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM101", Assert.Single(await run.AnalyzeAsync()).Id);
        Assert.Null(run.Output.GetTypeByMetadataName("Demo.Read+Handler"));
    }

    [Fact]
    public async Task Generate_Should_ReportOnlyFOAM210_When_AMessageCallsAStepWhoseBodyCallsAMissingStep()
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            {{Usings}}
            [Step] public partial record Broken
            {
                private IStep<int> Execute() => S.DoesNotExist();
            }
            [Step] public partial record Read : IQuery<Read.Result>
            {
                private IStep<int> Execute() => new Broken();
            }
            """,
            withMocha: true);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM210", Assert.Single(await run.AnalyzeAsync()).Id);
        Assert.Null(run.Output.GetTypeByMetadataName("Demo.Read+Handler"));
    }

    [Theory]
    // The original R18 bare constructor is now supported by m6x.15. Use an unsupported construction expression.
    [InlineData("R18", "private IStep<int> Execute() => new Handwritten() with { };", "FOAM201")]
    [InlineData("R19", "private IStep<int> Execute() { var x = 1; return S.Load().Map(_ => x); }", "FOAM211")]
    [InlineData("N09", "private IStep<int> Execute() => S.Nope().OrElse(_ => Ok(0));", "FOAM210")]
    [InlineData("N10a", "private IStep<int> Execute() => S.Intermediate().OrElse(_ => new Gone());", "FOAM308")]
    public async Task Generate_Should_EmitNoHandler_When_TheCalleeHasAPlanError(
        string row,
        string execute,
        string expected)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            {{Usings}}
            {{Load}}
            {{Handwritten}}
            public record Gone;
            [Step] public partial record Broken
            {
                {{execute}}
            }
            [Step] public partial record Read : IQuery<Read.Result>
            {
                private IStep<int> Execute() => new Broken();
            }
            """,
            name: row,
            withMocha: true);

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal(expected, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Null(run.Output.GetTypeByMetadataName("Demo.Read+Handler"));
        Assert.DoesNotContain(run.Result.GeneratedSources, source => source.HintName == "Foam.Mocha.Module.g.cs");
        Assert.Equal(
            Accessibility.Internal,
            run.Output.GetTypeByMetadataName("Demo.Read+Result")!.DeclaredAccessibility);
        var message = run.Output.GetTypeByMetadataName("Demo.Read")!;
        Assert.Contains(message.Interfaces, i => i.Name == "IStep" && i.Arity == 1);
        Assert.DoesNotContain(message.Interfaces, i => i.Name == "IStep" && i.Arity == 2);
    }

    [Fact]
    public async Task Generate_Should_EmitNoHandler_When_ASecondLevelCalleeHasAPlanError()
    {
        var run = new CompilationTest(
            $$"""
            {{Usings}}
            [Step] public partial record Broken
            {
                private IStep<int> Execute() { var value = 1; return Ok(value); }
            }
            [Step] public partial record Middle
            {
                private IStep<int> Execute() => new Broken();
            }
            [Step] public partial record Read : IQuery<Read.Result>
            {
                private IStep<int> Execute() => new Middle();
            }
            """,
            withMocha: true).Run();

        Assert.Equal("FOAM211", Assert.Single(await run.AnalyzeAsync()).Id);
        Assert.Null(run.Output.GetTypeByMetadataName("Demo.Read+Handler"));
        Assert.DoesNotContain(run.Result.GeneratedSources, source => source.HintName == "Foam.Mocha.Module.g.cs");
    }

    [Theory]
    [InlineData("private IStep<int> Execute() { var x = 1; return Ok(x); }", "FOAM211")]
    [InlineData("private IStep<int> Execute() => S.Nope().OrElse(_ => Ok(0));", "FOAM210")]
    public async Task Generate_Should_EmitNoHandler_When_AMessageHasItsOwnPlanError(string execute, string expected)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            {{Usings}}
            [Step] public partial record Read : IQuery<Read.Result>
            {
                {{execute}}
            }
            """,
            withMocha: true);

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal(expected, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Null(run.Output.GetTypeByMetadataName("Demo.Read+Handler"));
        Assert.DoesNotContain(run.Result.GeneratedSources, source => source.HintName == "Foam.Mocha.Module.g.cs");
        Assert.Equal(
            Accessibility.Internal,
            run.Output.GetTypeByMetadataName("Demo.Read+Result")!.DeclaredAccessibility);
        var message = run.Output.GetTypeByMetadataName("Demo.Read")!;
        Assert.Contains(message.Interfaces, i => i.Name == "IStep" && i.Arity == 1);
        Assert.DoesNotContain(message.Interfaces, i => i.Name == "IStep" && i.Arity == 2);
    }

    [Fact]
    public async Task Generate_Should_KeepTheHandler_When_ACalleeOnlyWarns()
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            {{Usings}}
            [Step] public partial record Warns
            {
                private IStep<int> Execute() => Ok(1).OrElse(Ok(2));
            }
            [Step] public partial record Read : IQuery<Read.Result>
            {
                private IStep<int> Execute() => new Warns();
            }
            """,
            withMocha: true);
        test.Add("class Helper { int Value => 1; }", "Other.cs");

        // act
        var initial = test.Run();
        test.Replace("Other.cs", "class Helper { int Value => 2; }");
        var edited = test.Run();

        // assert
        var warning = Assert.Single(await edited.AnalyzeAsync());
        Assert.Equal("FOAM309", warning.Id);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.NotNull(edited.Output.GetTypeByMetadataName("Demo.Read+Handler"));
        Assert.Equal(
            initial.Result.GeneratedSources.Select(source => (source.HintName, source.SourceText.ToString())),
            edited.Result.GeneratedSources.Select(source => (source.HintName, source.SourceText.ToString())));
        var outputs = edited.Result.TrackedOutputSteps["SourceOutput"].SelectMany(static step => step.Outputs);
        Assert.All(outputs, static output => Assert.Equal(IncrementalStepRunReason.Cached, output.Reason));
    }

    [Fact]
    public async Task Generate_Should_SkipFOAM601_When_AMessageCallsAStepWithAnIncompleteCall()
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            {{Usings}}
            [Step] public partial record Broken
            {
                private IStep<int> Execute() => Unknown(;
            }
            [Step] public partial record Read : IQuery<Read.Result>
            {
                private IStep<int> Execute() => new Broken();
            }
            """,
            withMocha: true);

        // act
        var run = test.Run();

        // assert
        var diagnostics = await run.AnalyzeAsync();
        Assert.Contains(diagnostics, d => d.Id == "FOAM210");
        Assert.Contains(diagnostics, d => d.Id == "FOAM217");
        Assert.DoesNotContain(diagnostics, d => d.Id == "FOAM601");
        Assert.Null(run.Output.GetTypeByMetadataName("Demo.Read+Handler"));
    }

    [Fact]
    public async Task Generate_Should_NameTheHandwrittenCall_When_ASeparateCalleeIsInvalid()
    {
        // Guard: an invalid callee must not hide an independent unknown error source.
        // arrange
        var test = new CompilationTest(
            $$"""
            {{Usings}}
            {{Load}}
            {{Handwritten}}
            [Step] public sealed record Broken
            {
                private Result<int> Execute() => Ok(1);
            }
            [Step] public partial record Read(bool UseBroken) : IQuery<Read.Result>
            {
                private IStep<int> Execute() => UseBroken ? new Broken() : new Handwritten();
            }
            """,
            withMocha: true);

        // act
        var run = test.Run();

        // assert
        var diagnostics = await run.AnalyzeAsync();
        Assert.Contains(diagnostics, d => d.Id == "FOAM101");
        var issue = Assert.Single(diagnostics, d => d.Id == "FOAM601");
        Assert.Contains("Handle every error of 'new Handwritten()'", issue.GetMessage());
        Assert.Null(run.Output.GetTypeByMetadataName("Demo.Read+Handler"));
    }

    [Fact]
    public async Task Generate_Should_KeepResultInternal_When_AMessageCannotProjectItsErrors()
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            {{Usings}}
            [Step] public partial record Read : IQuery<Read.Result>
            {
                private IStep<int> Execute() => S.DoesNotExist();
            }
            """,
            withMocha: true);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM210", Assert.Single(await run.AnalyzeAsync()).Id);
        var result = run.Output.GetTypeByMetadataName("Demo.Read+Result")!;
        Assert.Equal(Accessibility.Internal, result.DeclaredAccessibility);
        Assert.DoesNotContain(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            d => d.Id is "CS0426" or "CS0061");
    }

    [Fact]
    public void Generate_Should_ReuseFOAM304Output_When_AnUnrelatedFileChanges()
    {
        // arrange
        var source = $$"""
            {{Usings}}
            {{Load}}
            [Step] public partial record Read
            {
                private IStep<int> Execute() => S.Load().OrElse(Ok(1));
            }
            """;
        var test = new CompilationTest(source);
        test.Add("class Helper { int Value => 1; }", "Other.cs");
        var initial = test.Run();

        // act
        test.Replace("Other.cs", "class Helper { int Value => 2; }");
        var edited = test.Run();
        test.Replace("Steps.cs", source + "\n// Same diagnostic span in a new tree.");
        var replaced = test.Run();

        // assert
        var location = Assert.Single(initial.GeneratorDiagnostics, d => d.Id == "FOAM304").Location;
        Assert.Equal(location, Assert.Single(edited.GeneratorDiagnostics, d => d.Id == "FOAM304").Location);
        var outputs = edited.Result.TrackedOutputSteps["SourceOutput"].SelectMany(static step => step.Outputs);
        Assert.All(outputs, static output => Assert.Equal(IncrementalStepRunReason.Cached, output.Reason));
        var replacedLocation = Assert.Single(replaced.GeneratorDiagnostics, d => d.Id == "FOAM304").Location;
        Assert.Equal(location.SourceSpan, replacedLocation.SourceSpan);
        Assert.NotSame(location.SourceTree, replacedLocation.SourceTree);
        Assert.Same(
            replaced.Output.SyntaxTrees.Single(tree => tree.FilePath == "Steps.cs"),
            replacedLocation.SourceTree);
    }

    [Theory]
    [InlineData("OrElse(Ok(1))")]
    public void Generate_Should_SuppressFOAM304_When_TheCallIsUnderAPragma(string recovery)
    {
        // arrange
        var source = $$"""
            {{Usings}}
            {{Load}}
            #pragma warning disable FOAM304
            [Step] public partial record Read
            {
                private IStep<int> Execute() => S.Load().{{recovery}};
            }
            #pragma warning restore FOAM304
            [Step] public partial record Unsuppressed
            {
                private IStep<int> Execute() => S.Load().{{recovery}};
            }
            """;

        // act
        var run = new CompilationTest(source).Run();

        // assert
        var warning = Assert.Single(run.GeneratorDiagnostics, d => !d.IsSuppressed);
        Assert.Equal("FOAM304", warning.Id);
        Assert.NotNull(warning.Location.SourceTree);
        Assert.Contains("Unsuppressed", warning.GetMessage());
    }

    private static string RecoverySource(string selector)
        => $$"""
            {{Usings}}
            {{Load}}
            {{Handwritten}}
            public record Gone;
            [Step] public partial record Recovery
            {
                private IStep<int> Execute() => S.Intermediate().MapError({{selector}});
            }
            [Step] public partial record Read : IQuery<Read.Result>
            {
                private IStep<int> Execute() => new Recovery();
            }
            """;
}
