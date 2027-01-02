using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Tests;

public sealed class FinalFactoryCheckTests
{
    [Theory]
    [InlineData("")]
    [InlineData("[System.CodeDom.Compiler.GeneratedCode(\"Fixture\", \"1\")] ")]
    public async Task Analyze_Should_ReportFactoryMismatch_When_AHelperShadowsAStaticImport(string attribute)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            using static App.SExtensions;
            namespace App;

            public static partial class S
            {
                [Step] public sealed partial record Load(int Id)
                {
                    private Result<int> Execute() => Flow.Ok(Id);
                }
            }

            [Step] public sealed partial record Run
            {
                private static S.Load Load(int id) => new(id + 1);
                {{attribute}}private IStep<int> Execute() => Load(1);
            }
            """);

        // act
        var run = test.Run();

        // assert
        await AssertDiagnosticAsync(run, "FOAM206", "Load");
    }

    [Fact]
    public async Task Analyze_Should_ReportFactoryMismatch_When_AUsingChangesItsTarget()
    {
        // arrange
        var reference = new CompilationTest("""
            using Foam;
            namespace Library;

            public static partial class S
            {
                [Step] public sealed partial record Load(int Id)
                {
                    private Result<int> Execute() => Flow.Ok(Id);
                }
            }

            public static class Helpers
            {
                public static S.Load Load(object value) => new(42);
            }
            """, "FactoryLibrary").Run().EmitReference();
        var test = new CompilationTest("""
            using Foam;
            namespace Library.Consumer;
            using static SExtensions;
            using static Library.Helpers;

            public static partial class S
            {
                [Step] public sealed partial record Other
                {
                    private int Execute() => 0;
                }
            }

            [Step] public sealed partial record Run
            {
                private IStep<int> Execute() => Load(1);
            }
            """, reference: reference);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("Library.SExtensions", FindMethod(run.Input, "Load").ContainingType.ToDisplayString());
        Assert.Equal("Library.Helpers", FindMethod(run.Output, "Load").ContainingType.ToDisplayString());
        await AssertDiagnosticAsync(run, "FOAM206", "Load");
    }

    [Theory]
    [InlineData("Steps.cs")]
    [InlineData(@"C:\src\Steps.cs")]
    public async Task Analyze_Should_ReportFactoryMismatch_When_AnInstanceMethodWinsOverAWrapper(string path)
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            namespace App;

            public static partial class S
            {
                [Step] public sealed partial record Wrap(IStep<int> Next)
                {
                    private IStep<int> Execute() => Next;
                }

                [Step] public sealed partial record Load
                {
                    private Result<int> Execute() => Flow.Ok(1);
                    public Wrap Wrap() => new(Flow.Ok(42));
                }
            }

            [Step] public sealed partial record Run
            {
                private IStep<int> Execute() => S.Load().Wrap();
            }
            """);
        SetPath(test, path);

        // act
        var run = test.Run();

        // assert
        var issue = await AssertDiagnosticAsync(run, "FOAM206", "S.Load().Wrap");
        Assert.Contains("not 'App.S.Wrap'", issue.GetMessage());
    }

    [Fact]
    public async Task Analyze_Should_ReportFactoryMismatch_When_AReferencedOverloadWinsAfterGeneration()
    {
        // arrange
        var reference = new CompilationTest("""
            using Foam;
            namespace Library;

            public static partial class S
            {
                [Step] public sealed partial record Fetch(object Value)
                {
                    private Result<int> Execute() => Flow.Ok(1);
                }
            }

            public static partial class SExtensions
            {
                extension(S)
                {
                    public static S.Fetch Fetch(IStep<int> value) => new(42);
                }
            }
            """, "FactoryLibrary").Run().EmitReference();
        var test = new CompilationTest("""
            using Foam;
            using Library;
            namespace Consumer;

            [Step] public sealed partial record Token
            {
                private Result<int> Execute() => Flow.Ok(1);
            }

            [Step] public sealed partial record Run
            {
                private IStep<int> Execute() => Library.S.Fetch(new Token());
            }
            """, reference: reference);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(SpecialType.System_Object, FindMethod(run.Input, "Fetch").Parameters[0].Type.SpecialType);
        Assert.Equal("Foam.IStep<int>", FindMethod(run.Output, "Fetch").Parameters[0].Type.ToDisplayString());
        await AssertDiagnosticAsync(run, "FOAM206", "Library.S.Fetch");
    }

    [Fact]
    public async Task Analyze_Should_ReportErrorMismatch_When_AGeneratedErrorShadowsAnAuthoredError()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            namespace App;
            public sealed record Error;
            public sealed record Replacement;

            [Step] public sealed partial record Load
            {
                private Result<int> Execute() => Flow.Error(new Replacement());
            }

            [Step] public sealed partial record Run
            {
                private IStep<int> Execute() => new Load().OrElse(failure => failure switch { Replacement => (Result<int>)Flow.Error(new Error()), _ => failure });
            }
            """);
        SetPath(test, "/src/Steps.cs");
        var control = test.Run();
        SetPath(test, @"C:\src\Steps.cs");

        // act
        var run = test.RunFresh();

        // assert
        var expected = await FindMismatchAsync(control);
        var actual = await FindMismatchAsync(run);
        Assert.Contains("Name the concrete error type explicitly: 'global::App.Error'.", expected.GetMessage());
        Assert.Equal(expected.GetMessage(), actual.GetMessage());

        static async Task<Diagnostic> FindMismatchAsync(RunResult run)
        {
            run.AssertValid();
            var issues = await run.AnalyzeAsync();
            Assert.Equal(
                [("FOAM302", "Flow.Error(new Error())"), ("FOAM107", "Error")],
                issues.Select(static issue => (
                    issue.Id,
                    issue.Location.SourceTree!.GetText().ToString(issue.Location.SourceSpan))));
            return issues[0];
        }
    }

    // The plan passes a value that comes after the child on without a method of its own.
    [Theory]
    [InlineData("P.cs")]
    [InlineData(@"C:\src\P.cs")]
    [InlineData(@"sub\P.cs")]
    [InlineData("dir/\"quoted\".cs")]
    [InlineData("dir/line\nbreak.cs")]
    public async Task Analyze_Should_ReportFactoryMismatch_When_OnlyTheInferredTypeArgumentsChange(string path)
    {
        // arrange
        var test = CreateInspect("IStep<int>[]", "Flow.Ok(1), Convert(new[] { new Token() })");
        SetPath(test, path);

        // act
        var run = test.Run();

        // assert
        var input = FindMethod(run.Input, "Inspect");
        var output = FindMethod(run.Output, "Inspect");
        Assert.Equal(input.OriginalDefinition, output.OriginalDefinition, SymbolEqualityComparer.Default);
        Assert.Equal(SpecialType.System_Object, input.TypeArguments[1].SpecialType);
        Assert.Equal(SpecialType.System_String, output.TypeArguments[1].SpecialType);
        Assert.Empty(run.GeneratorDiagnostics);
        var issue = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal(("FOAM206", "Library.S.Inspect"), (issue.Id, ReadSource(issue)));
        // The method in the plan returns the step with the type argument that Foam read.
        Assert.Equal(
            ["CS0029"],
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
                .Select(static diagnostic => diagnostic.Id));
    }

    // The plan computes a value that comes before the child, so the value itself has the wrong type.
    [Theory]
    [InlineData("P.cs")]
    [InlineData(@"C:\src\P.cs")]
    [InlineData(@"sub\P.cs")]
    [InlineData("dir/\"quoted\".cs")]
    [InlineData("dir/line\nbreak.cs")]
    public async Task Analyze_Should_RejectTheValue_When_ItChangesTheInferredTypeArguments(string path)
    {
        // arrange
        var test = CreateInspect("IStep<int>[]", "data: Convert(new[] { new Token() }), next: Flow.Ok(1)");
        SetPath(test, path);

        // act
        var run = test.Run();

        // assert
        var input = FindMethod(run.Input, "Inspect");
        var output = FindMethod(run.Output, "Inspect");
        Assert.Equal(input.OriginalDefinition, output.OriginalDefinition, SymbolEqualityComparer.Default);
        Assert.Equal(SpecialType.System_Object, input.TypeArguments[1].SpecialType);
        Assert.Equal(SpecialType.System_String, output.TypeArguments[1].SpecialType);
        await AssertDiagnosticAsync(run, "FOAM206", "Convert(new[] { new Token() })");
    }

    [Fact]
    public void Generate_Should_AskForTheTypeArguments_When_AStepSelectsAnotherOverload()
    {
        // arrange
        var test = CreateInspect("IStep<int>", "data: Convert(new Token()), next: Flow.Ok(1)");

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM206", issue.Id);
        Assert.DoesNotContain(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    // The overload of Convert for the parameter type fits the argument only after the generator runs.
    private static CompilationTest CreateInspect(string parameterType, string arguments)
    {
        var reference = new CompilationTest("""
            using Foam;
            namespace Library;
            public sealed record Denied(string Code);

            [Step] public sealed partial record Refuse(string Code)
            {
                private Result<Unit> Execute() => Flow.Error(new Denied(Code));
            }

            public static partial class S
            {
                [Step] public sealed partial record Inspect<TValue, TData>(IStep<TValue> Next, TData Data)
                {
                    private IStep<TValue> Execute() => new Refuse(typeof(TData).Name).Then(Next);
                }
            }
            """, "FactoryLibrary").Run().EmitReference();
        return new CompilationTest($$"""
            using Foam;
            using Library;
            namespace Consumer;

            [Step] public sealed partial record Token
            {
                private Result<int> Execute() => Flow.Ok(1);
            }

            [Step] public sealed partial record Run
            {
                private static object Convert(object value) => 1;
                private static string Convert({{parameterType}} value) => "changed";
                private IStep<int> Execute() => Library.S.Inspect({{arguments}});
            }
            """, reference: reference);
    }

    [Fact]
    public async Task Analyze_Should_ShowExplicitTypeArguments_When_InferenceFails()
    {
        // arrange
        const string source = """
            using Foam;
            namespace App;

            public static partial class S
            {
                [Step] public sealed partial record Read
                {
                    private long Execute() => 42;
                }

                [Step] public sealed partial record Print<T>(T Value, T Other)
                {
                    private void Execute() { }
                }
            }

            [Step] public sealed partial record Run
            {
                private IStep<Unit> Execute() => S.Read().Then(value => S.Print(value, 0));
            }
            """;

        // act
        var run = new CompilationTest(source).Run();
        var issues = await run.AnalyzeAsync();
        var repaired = new CompilationTest(
            source.Replace("S.Print(value, 0)", "S.Print<long>(value, 0)", StringComparison.Ordinal)).Run();

        // assert
        var diagnostic = Assert.Single(issues);
        Assert.Equal("FOAM206", diagnostic.Id);
        Assert.Contains("Foam cannot infer the type arguments", diagnostic.GetMessage());
        Assert.Contains("S.Print<T>(value, 0)", diagnostic.GetMessage());
        Assert.Equal("", diagnostic.Properties["foam.fix"]);
        repaired.AssertValid();
        Assert.Empty(await repaired.AnalyzeAsync());
    }

    [Fact]
    public void Generate_Should_MapChoiceHelper_When_ThePathContainsBackslashes()
    {
        // arrange
        const string path = @"C:\src\Steps.cs";
        var test = new CompilationTest("""
            using Foam;
            namespace App;

            [Step] public sealed partial record Choose(bool First)
            {
                private IStep<int> Execute() => First switch { true => Flow.Ok(1), false => Flow.Ok(2) };
            }
            """);
        SetPath(test, path);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var generated = run.Output.SyntaxTrees.Single(tree => tree.FilePath.EndsWith("Foam.PlanNodes.App.Choose.0.g.cs", StringComparison.Ordinal));
        var helper = generated.GetRoot(TestContext.Current.CancellationToken).DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Single(method => method.Identifier.ValueText == "Execute_Switch");
        Assert.Equal(path, helper.Body!.Statements.Single().GetLocation().GetMappedLineSpan().Path);
    }

    [Theory]
    [InlineData("Other.cs")]
    [InlineData("")]
    public async Task Analyze_Should_ReportFactoryMismatch_When_AnEmittedWitnessCannotBeFound(string replacementPath)
    {
        // arrange
        var run = new CompilationTest("""
            using Foam;
            namespace App;

            public static partial class S
            {
                [Step] public sealed partial record Token
                {
                    private Result<int> Execute() => Flow.Ok(1);
                }

                [Step] public sealed partial record Load(object Value)
                {
                    private Result<int> Execute() => Flow.Ok(1);
                }
            }

            [Step] public sealed partial record Run
            {
                private IStep<int> Execute() => S.Load(S.Token());
            }
            """).Run();
        var cancellationToken = TestContext.Current.CancellationToken;
        var generated = run.Result.GeneratedSources.Single(source => source.HintName == "Foam.PlanNodes.App.Run.0.g.cs");
        var directive = Assert.Single(generated.SyntaxTree.GetRoot(cancellationToken).DescendantTrivia()
            .Select(trivia => trivia.GetStructure()).OfType<LineSpanDirectiveTriviaSyntax>());
        var change = replacementPath.Length == 0
            ? new TextChange(directive.FullSpan, "")
            : new TextChange(directive.File.Span, $"\"{replacementPath}\"");
        var text = generated.SourceText.WithChanges(change);
        var replacement = CSharpSyntaxTree.ParseText(text, (CSharpParseOptions)generated.SyntaxTree.Options,
            generated.SyntaxTree.FilePath, cancellationToken: cancellationToken);

        // act
        var broken = run with { Output = run.Output.ReplaceSyntaxTree(generated.SyntaxTree, replacement) };

        // assert
        var issue = await AssertDiagnosticAsync(broken, "FOAM206", "S.Load");
        Assert.Contains("the factory construction used in the plan", issue.GetMessage());
    }

    private static void SetPath(CompilationTest test, string path)
    {
        var tree = Assert.Single(test.Compilation.SyntaxTrees);
        var text = tree.GetText(TestContext.Current.CancellationToken).ToString();
        test.Remove(tree.FilePath);
        test.Add(text, path);
    }

    private static async Task<Diagnostic> AssertDiagnosticAsync(RunResult run, string id, string site)
    {
        run.AssertValid();
        var issue = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal(id, issue.Id);
        Assert.Equal(site, ReadSource(issue));
        return issue;
    }

    private static string ReadSource(Diagnostic issue)
        => issue.Location.SourceTree!.GetText().ToString(issue.Location.SourceSpan);

    private static IMethodSymbol FindMethod(Compilation compilation, string name)
    {
        var tree = compilation.SyntaxTrees.First();
        var call = tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>().Single(call => call.Expression switch
        {
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText == name,
            SimpleNameSyntax simple => simple.Identifier.ValueText == name,
            _ => false
        });
        return (IMethodSymbol)compilation.GetSemanticModel(tree).GetSymbolInfo(call).Symbol!;
    }
}
