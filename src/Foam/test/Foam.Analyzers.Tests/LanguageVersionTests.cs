using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Foam.Analyzers.Tests;

public sealed class LanguageVersionTests
{
    private const string Leaf = """
        using Foam;
        using static Foam.Flow;
        namespace Projects;
        public sealed record TooLarge(int Value);
        public static partial class S
        {
            [Step] public sealed partial record Check(int Value)
            {
                private Result<int> Execute() => Value > 100 ? Error(new TooLarge(Value)) : Ok(Value);
            }
        }
        """;

    private const string Composition = """
        using Foam;
        using static Projects.SExtensions;
        using static Projects.Features.SExtensions;
        namespace Projects.Features;
        public static partial class S
        {
            [Step] public sealed partial record CheckTwice(int Value)
            {
                private IStep<int> Execute() => from first in Check(Value) from second in Check(first) select second;
            }
        }
        [Step] public sealed partial record CheckOften(int Value)
        {
            private IStep<int> Execute() => CheckTwice(Value).Then(value => CheckTwice(value));
        }
        """;

    // The code that Hot Chocolate generates for a resolver with arguments needs C# 12, so this one has none.
    private const string Mutations = """
        using HotChocolate.Types;
        namespace Api;
        [MutationType]
        public static partial class Mutations
        {
            public static Projects.S.Check CheckValue() => new Projects.S.Check(1);
        }
        """;

    [Theory]
    [InlineData(LanguageVersion.CSharp10, "10.0")]
    [InlineData(LanguageVersion.CSharp11, "11.0")]
    [InlineData(LanguageVersion.CSharp12, "12.0")]
    [InlineData(LanguageVersion.CSharp13, "13.0")]
    [InlineData(LanguageVersion.CSharp14, "14.0")]
    public async Task Generate_Should_ReportOneError_When_TheLanguageVersionIsTooOld(
        LanguageVersion version,
        string name)
    {
        // arrange
        var test = new CompilationTest(Leaf, languageVersion: version);
        test.Add(Composition, "Composition.cs");

        // act
        var run = test.Run();
        var issue = Assert.Single(await run.AnalyzeAsync());

        // assert
        Assert.Equal("FOAM702", issue.Id);
        Assert.Equal(DiagnosticSeverity.Error, issue.Severity);
        Assert.Equal(
            $"This project uses C# {name}. The code that Foam generates for its steps needs C# 15. "
            + "Remove 'LangVersion' from the project, or set it to 15 or later. "
            + "See https://chillicream.com/docs/foam/diagnostics/foam702 or docs/diagnostics/foam702.md in the Foam package.",
            issue.GetMessage());
        Assert.Equal("Steps.cs", issue.Location.GetLineSpan().Path);
        Assert.Equal(
            "Check",
            run.Input.SyntaxTrees[0].GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan));
    }

    [Theory]
    [InlineData(LanguageVersion.CSharp10)]
    [InlineData(LanguageVersion.CSharp14)]
    public void Generate_Should_KeepGroupedImportsValid_When_TheLanguageVersionIsTooOld(LanguageVersion version)
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using static Shop.Clients_WriteExtensions;
            using static Shop.Clients_WriteStepExtensions;
            namespace Shop;
            public static partial class Clients
            {
                public static partial class Write
                {
                    [Step] public sealed partial record Delete(int Id)
                    {
                        private int Execute() => Id;
                    }
                    [Step] public sealed partial record Forward<T>(IStep<T> Next)
                    {
                        private IStep<T> Execute() => Next;
                    }
                }
            }
            """,
            languageVersion: version);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(["FOAM702"], run.GeneratorDiagnostics.Select(static issue => issue.Id));
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static issue => issue.Severity == DiagnosticSeverity.Error));
    }

    // A build prints the errors of declarations and using directives next to the errors of a generator, and stops there.
    [Fact]
    public void Generate_Should_LeaveOnlyErrorsInMethodBodies_When_TheLanguageVersionIsTooOld()
    {
        // arrange
        var test = new CompilationTest(Leaf, languageVersion: LanguageVersion.CSharp14);
        test.Add(Composition, "Composition.cs");

        // act
        var run = test.Run();

        // assert
        Assert.Empty(
            run.Output.GetDeclarationDiagnostics(TestContext.Current.CancellationToken)
                .Where(static issue => issue.Severity >= DiagnosticSeverity.Warning));
        Assert.All(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static issue => issue.Severity >= DiagnosticSeverity.Warning),
            issue => Assert.Contains(issue.Location.SourceTree, run.Input.SyntaxTrees));
    }

    [Theory]
    [InlineData(ReportDiagnostic.Suppress)]
    [InlineData(ReportDiagnostic.Warn)]
    public void Generate_Should_KeepTheError_When_TheProjectSwitchesItOff(ReportDiagnostic setting)
    {
        // arrange
        var test = new CompilationTest(
            "#pragma warning disable FOAM702\n" + Leaf,
            languageVersion: LanguageVersion.CSharp14);
        test.Add(
            "[assembly: System.Diagnostics.CodeAnalysis.SuppressMessage(\"Foam\", \"FOAM702\")]",
            "Suppressions.cs");
        test.SetOptions(test.Compilation.Options.WithSpecificDiagnosticOptions([new("FOAM702", setting)]));

        // act
        var issue = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        Assert.Equal(("FOAM702", DiagnosticSeverity.Error, false), (issue.Id, issue.Severity, issue.IsSuppressed));
    }

    [Theory]
    [InlineData(LanguageVersion.CSharp15)]
    [InlineData(LanguageVersion.Latest)]
    [InlineData(LanguageVersion.LatestMajor)]
    [InlineData(LanguageVersion.Default)]
    [InlineData(LanguageVersion.Preview)]
    public async Task Generate_Should_BuildTheSteps_When_TheLanguageVersionIsSupported(LanguageVersion version)
    {
        // arrange
        var test = new CompilationTest(Leaf, languageVersion: version);
        test.Add(Composition, "Composition.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Fact]
    public async Task Generate_Should_ReportNothing_When_AnOlderProjectOnlyUsesTheStepsOfAnotherOne()
    {
        // arrange
        var library = new CompilationTest(Leaf, "Library").Run().EmitReference();
        var test = new CompilationTest(
            """
            public static class Runner
            {
                public static Foam.IStep<int> Create() => new Projects.S.Check(1);
            }
            """,
            reference: library,
            languageVersion: LanguageVersion.CSharp14);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Empty(run.Result.GeneratedSources);
    }

    [Theory]
    [InlineData(LanguageVersion.CSharp11)]
    [InlineData(LanguageVersion.CSharp13)]
    public async Task Generate_Should_ReportOnlyTheVersion_When_AnOlderProjectWithAStepHasResolvers(
        LanguageVersion version)
    {
        // arrange
        var library = new CompilationTest(Leaf, "Library").Run().EmitReference();
        var test = new CompilationTest(
            Mutations,
            reference: library,
            withHotChocolate: true,
            languageVersion: version);
        test.Add(
            """
            using Foam;
            namespace Api;
            [Step] public sealed partial record Count { private int Execute() => 1; }
            """,
            "Count.cs");

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM702", Assert.Single(await run.AnalyzeAsync()).Id);
        Assert.Equal(["Foam.Steps.g.cs"], GeneratedFiles(run));
        Assert.DoesNotContain(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            static issue => issue.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public async Task Generate_Should_CompleteTheResolvers_When_AnOlderProjectDeclaresNoStep()
    {
        // arrange
        var library = new CompilationTest(Leaf, "Library").Run().EmitReference();
        var test = new CompilationTest(
            Mutations,
            reference: library,
            withHotChocolate: true,
            languageVersion: LanguageVersion.CSharp12);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal(["Foam.HotChocolate.g.cs"], GeneratedFiles(run));
    }

    [Fact]
    public async Task Generate_Should_ReportOnlyTheVersion_When_AnOlderProjectDeclaresAMessage()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            namespace Api;
            [Step] public sealed partial record Count(int Id) : Mocha.Mediator.IQuery<int>
            {
                private int Execute() => Id;
            }
            """,
            withMocha: true,
            languageVersion: LanguageVersion.CSharp11);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM702", Assert.Single(await run.AnalyzeAsync()).Id);
        Assert.Equal(["Foam.Steps.g.cs"], GeneratedFiles(run));
        Assert.DoesNotContain(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            static issue => issue.Severity == DiagnosticSeverity.Error);
    }

    private static IEnumerable<string> GeneratedFiles(RunResult run)
        => run.Result.GeneratedSources.Select(static source => source.HintName);
}
