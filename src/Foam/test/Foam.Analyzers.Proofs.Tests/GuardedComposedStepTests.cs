using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed partial class GuardedComposedStepTests
{
    private const string Library = """
        using Foam;
        using static Foam.Flow;

        namespace Library;

        public sealed class Ready;
        internal sealed class Hidden;
        public sealed record Missing;

        public static partial class S
        {
            [Step] public sealed partial record Check([Ensures<Ready>] int Value)
            {
                private static bool IsReady([Proves<Ready>] int value) => true;

                private IStep<Unit> Execute() => IsReady(Value) ? Ok() : Error("unchecked");
            }

            [Step] public sealed partial record Work([Requires<Ready>] int Value)
            {
                private void Execute() { }
            }

            [Step] public sealed partial record HiddenWork([Requires<Hidden>] int Value)
            {
                private void Execute() { }
            }

            [Step, Requires<Ready>] public sealed partial record ScopedWork
            {
                private void Execute() { }
            }

            [Step] public sealed partial record Unguarded
            {
                private void Execute() { }
            }

            [Step] public sealed partial record WorkWith<T>([Requires(nameof(T))] int Value)
            {
                private void Execute() { }
            }

            [Step] public sealed partial record Refuse
            {
                private Result<Unit> Execute() => Error(new Missing());
            }

            [Step] public sealed partial record Forward(IStep<Unit> Child)
            {
                private IStep<Unit> Execute() => Child;
            }
        }
        """;

    private static readonly Lazy<MetadataReference> s_reference = new(() =>
        new CompilationTest(Library, "Library").Run().EmitReference()
    );

    [Theory]
    [InlineData("from value in Stored select value", "Stored")]
    [InlineData("Ok().Then(_ => _instance)", "_instance")]
    [InlineData("Id == 1 ? Property : Ok()", "Property")]
    [InlineData("Id switch { 1 => Input, _ => Ok() }", "Input")]
    [InlineData("Ok().Do(_ => Items[0])", "Items[0]")]
    [InlineData("Refuse().OrElse(_ => Stored)", "Stored")]
    [InlineData("Forward(Items[0])", "Items[0]")]
    [InlineData("Using(Ok(new MemoryStream()), _ => Stored)", "Stored")]
    [InlineData("Stored.Finally(Ok())", "Stored")]
    [InlineData("Ok().Finally(Stored)", "Stored")]
    [InlineData("When(Id == 1, Stored)", "Stored")]
    [InlineData("When(action: Stored, condition: Id == 1)", "Stored")]
    [InlineData("When(Id == 1, When(Id == 2, Stored))", "Stored")]
    [InlineData("When(Id == 1, (IStep<Unit>)Stored)", "Stored")]
    [InlineData("from value in Ok(Id) select When(value == 1, Stored)", "Stored")]
    [InlineData("from value in Closed select value", "Closed")]
    [InlineData("LocalRead().Then(_ => Stored)", "Stored")]
    [InlineData("Check(Id).Then(_ => Stored)", "Stored")]
    [InlineData("from value in Scoped select value", "Scoped")]
    [InlineData("from value in HiddenStep select value", "HiddenStep", "FOAM205", "Library.Hidden")]
    public async Task Generate_Should_ReportTheRequiredCondition_When_AComposedStepHidesItsInputs(
        string body,
        string expression,
        string id = "FOAM401",
        string condition = "Library.Ready")
    {
        // arrange
        var test = Create(body, imported: true);

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        var issue = Assert.Single(
            await run.AnalyzeAsync(),
            static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Equal(id, issue.Id);
        var tree = Assert.IsType<SyntaxTree>(issue.Location.SourceTree, exactMatch: false);
        Assert.Equal(
            expression,
            tree.GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan));
        var page = id.ToLowerInvariant();
        Assert.Equal(
            $"'{expression}' in 'App.Job' requires '{condition}'. "
                + "Foam checks the conditions of a step only where the composition calls it. "
                + "Call the step in the composition. "
                + $"See https://chillicream.com/docs/foam/diagnostics/{page} or docs/diagnostics/{page}.md in the Foam package.",
            issue.GetMessage());
    }

    [Theory]
    [InlineData("When(Id == 1, Work(Id))")]
    [InlineData("When(action: Work(Id), condition: Id == 1)")]
    [InlineData("When(Id == 1, When(Id > 0, Work(Id)))")]
    [InlineData("When(Id == 1, (IStep<Unit>)Work(Id))")]
    [InlineData("from value in Ok(Id) where When(value == 1, Work(value)) select default(Unit)")]
    [InlineData("from value in Ok(Id) select When(value == 1, Work(value))")]
    [InlineData("Ok(Id).Do(value => When(value == 1, Work(value))).Map(_ => default(Unit))")]
    public async Task Analyze_Should_RequireProof_When_WhenRunsAGuardedStep(string body)
    {
        // arrange
        var run = Create(body, imported: true).Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues, diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Equal("FOAM401", issue.Id);
        Assert.StartsWith("'Work(", issue.GetMessage());
    }

    [Fact]
    public void Generate_Should_RejectTheAction_When_ItUsesAVariableDeclaredInTheCondition()
    {
        // arrange
        var test = Create("When(Id is var value && value > 0, Check(value))", imported: true);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(
            run.GeneratorDiagnostics,
            diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Equal("FOAM201", issue.Id);
        Assert.Contains("Declare 'value' in the expression that reads it", issue.GetMessage());
    }

    [Theory]
    [InlineData("from value in Stored select value", false, "FOAM214")]
    [InlineData("Input", false, "FOAM214")]
    [InlineData("Stored", false, "FOAM214")]
    [InlineData("Property", false, "FOAM214")]
    [InlineData("from value in Ok() let item = Stored from result in item select result", true, "FOAM205")]
    [InlineData("Forward(Property)", true, "FOAM214")]
    [InlineData("Ok().Finally(WithoutConditions)", true, "FOAM503")]
    public async Task Generate_Should_KeepTheExistingError_When_TheCompositionAlreadyRejectsTheStepValue(
        string body,
        bool imported,
        string expected)
    {
        // arrange
        var test = Create(body, imported);

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        var issue = Assert.Single(
            await run.AnalyzeAsync(),
            static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Equal(expected, issue.Id);
    }

    [Theory]
    [InlineData("Ok().Then(_ => WithoutConditions)")]
    [InlineData("from value in Plain select value")]
    [InlineData("Check(Id).Then(_ => Work(Id))")]
    [InlineData("Check(Id).Then(_ => Forward(Work(Id)))")]
    [InlineData("Check(Id).Then(_ => When(Id == 1, When(Id > 0, Work(Id))))")]
    [InlineData("When(Id == 1, from value in Ok(Id) where LocalRead() select default(Unit))")]
    [InlineData("from value in Ok(Id) where When(value > 0, LocalRead()) select default(Unit)")]
    public async Task Generate_Should_KeepUnguardedValuesAndVisibleCheckedCalls(string body)
    {
        // arrange
        var test = Create(body, imported: true);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    private static CompilationTest Create(string body, bool imported)
    {
        var test = new CompilationTest(
            $$"""
            using System.IO;
            using Foam;
            using Library;
            using static Foam.Flow;
            using static Library.SExtensions;
            using static App.SExtensions;

            namespace App;

            public static partial class S
            {
                [Step] public sealed partial record LocalRead
                {
                    private void Execute() { }
                }
            }

            [Step] public sealed partial record Job(int Id, Library.S.Work Input, Library.S.Unguarded Plain)
            {
                private static readonly IStep<Unit> WithoutConditions = Ok();
                private static readonly Library.S.Work Stored = new(1);
                private static readonly Library.S.Work[] Items = [Stored];
                private static readonly Library.S.WorkWith<Ready> Closed = new(1);
                private static readonly Library.S.ScopedWork Scoped = new();
                private static readonly Library.S.HiddenWork HiddenStep = new(1);
                private readonly Library.S.Work _instance = new(1);
                private Library.S.Work Property => Stored;

                private IStep<Unit> Execute() => {{body}};
            }
            """,
            reference: imported ? s_reference.Value : null);
        if (!imported)
        {
            test.Add(Library, "Library.cs");
        }
        return test;
    }
}
