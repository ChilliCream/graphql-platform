using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed partial class GuardedComposedStepTests
{
    private const string ResultLibrary = """
        using Foam;
        using static Foam.Flow;

        namespace Library;

        public sealed class Authorized;
        public sealed class Available;
        internal sealed class Hidden;
        public sealed record Missing;

        public static partial class Items
        {
            [Step] public sealed partial record Load(int Id)
            {
                [return: Requires<Authorized>]
                private int Execute() => Id;
            }

            [Step] public sealed partial record LoadHidden(int Id)
            {
                [return: Requires<Hidden>]
                private int Execute() => Id;
            }

            [Step] public sealed partial record LoadWith<T>(T Value)
            {
                [return: Requires<Authorized>]
                private T Execute() => Value;
            }

            [Step] public sealed partial record LoadBoth([Requires<Available>] int Id)
            {
                [return: Requires<Authorized>]
                private int Execute() => Id;
            }

            [Step] public sealed partial record Miss
            {
                private Result<int> Execute() => Error(new Missing());
            }

            [Step] public sealed partial record Forward(IStep<int> Child)
            {
                private IStep<int> Execute() => Child;
            }
        }

        [StepContract(RequiresResult = [typeof(Authorized)])]
        public sealed class Manual : IStep<int>
        {
            public IPlan<int> Plan => throw new System.NotSupportedException();
        }
        """;

    private static readonly Lazy<MetadataReference> s_resultReference = new(() =>
        new CompilationTest(ResultLibrary, "Library").Run().EmitReference()
    );

    public static MatrixTheoryData<string, string> SourceStoredResultCases
        => new(
            [
                "WORK",
                "from value in WORK select value",
                "Ok(0).Then(_ => WORK)",
                "Ok(0).Then(WORK)",
                "Ok(0).Do(_ => WORK)",
                "Ok(0).Do(WORK)",
                "Id == 1 ? WORK : Ok(0)",
                "Id switch { 1 => WORK, _ => Ok(0) }",
                "When(Id == 1, WORK.Map(_ => default(Unit))).Map(_ => Id)",
                "Items.Miss().OrElse(_ => WORK)",
                "Items.Miss().OrElse(WORK)",
                "WORK.Finally(Ok())",
                "Ok(Id).Finally(WORK.Map(_ => default(Unit)))",
                "Using(Ok(new MemoryStream()), _ => WORK)",
                "Items.Forward(WORK)"
            ],
            ["Input", "Stored", "Property"]);

    [Theory]
    [MemberData(nameof(SourceStoredResultCases))]
    public async Task Generate_Should_ReportFoam205_When_ThePlanRunsAStoredSourceLookup(string body, string expression)
    {
        // arrange
        var test = CreateResultJob(body.Replace("WORK", expression, StringComparison.Ordinal), referenced: false);

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var issues = await run.AnalyzeAsync();

        // assert
        AssertStoredResultDiagnostic(issues, expression, "'Library.Authorized' on its result");
    }

    [Theory]
    [InlineData("Input", "Input")]
    [InlineData("Stored", "Stored")]
    [InlineData("Property", "Property")]
    [InlineData("Collection[0]", "Collection[0]")]
    [InlineData("from value in Input select value", "Input")]
    [InlineData("Ok(0).Then(_ => Stored)", "Stored")]
    [InlineData("Ok(0).Then(Stored)", "Stored")]
    [InlineData("Ok(0).Do(_ => Collection[0])", "Collection[0]")]
    [InlineData("Ok(0).Do(Property)", "Property")]
    [InlineData("Id == 1 ? Property : Ok(0)", "Property")]
    [InlineData("Id switch { 1 => Input, _ => Ok(0) }", "Input")]
    [InlineData("When(Id == 1, Stored.Map(_ => default(Unit))).Map(_ => Id)", "Stored")]
    [InlineData("Items.Miss().OrElse(_ => Stored)", "Stored")]
    [InlineData("Items.Miss().OrElse(Stored)", "Stored")]
    [InlineData("Stored.Finally(Ok())", "Stored")]
    [InlineData("Ok(Id).Finally(Stored.Map(_ => default(Unit)))", "Stored")]
    [InlineData("Using(Ok(new MemoryStream()), _ => Stored)", "Stored")]
    [InlineData("Items.Forward(Collection[0])", "Collection[0]")]
    [InlineData("Items.Forward(Input)", "Input")]
    [InlineData("HiddenStep", "HiddenStep", "'Library.Hidden' on its result")]
    [InlineData("Closed", "Closed")]
    [InlineData("ManualStep", "ManualStep")]
    [InlineData("Both", "Both", "'Library.Available' on input 'Id', 'Library.Authorized' on its result")]
    public async Task Generate_Should_ReportFoam205_When_ThePlanRunsAStoredReferencedLookup(
        string body,
        string expression,
        string requirements = "'Library.Authorized' on its result")
    {
        // arrange
        var test = CreateResultJob(body, referenced: true);

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var issues = await run.AnalyzeAsync();

        // assert
        AssertStoredResultDiagnostic(issues, expression, requirements);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_ReportTheConversion_When_AStoredLookupIsHiddenBehindIStep(bool referenced)
    {
        // arrange
        var test = CreateResultJob("Erased", referenced);
        test.Add(
            """
            using Foam;
            using Library;

            public static class Wiring
            {
                public static App.Read Make(Items.Load stored) => new(1, new Items.Load(2), stored);
            }
            """,
            "Wiring.cs");

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM410", "Wiring.cs", "stored"), (issue.Id, issue.Location.SourceTree!.FilePath, Code(issue)));
    }

    [Theory]
    [InlineData("Part()")]
    [InlineData("Part().Then(_ => Part())")]
    public async Task Generate_Should_ReportFoam205Once_When_ThePrivateCompositionReturnsAStoredLookup(string body)
    {
        // arrange
        var test = CreateResultJob(body, referenced: true, "private IStep<int> Part() => Stored;");

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var issues = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues, static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Equal("FOAM205", issue.Id);
        Assert.Equal("Stored", Code(issue));
    }

    [Fact]
    public async Task Analyze_Should_RejectTheHelper_When_ItsParameterIsAStoredLookup()
    {
        // arrange
        var test = CreateResultJob(
            "Part(Input)",
            referenced: true,
            "private IStep<int> Part(Items.Load lookup) => lookup;");

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var issues = (await run.AnalyzeAsync())
            .Where(static issue => issue.Severity == DiagnosticSeverity.Error)
            .ToArray();

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM231", issue.Id);
        var text = run.Input.SyntaxTrees.Single().GetText(TestContext.Current.CancellationToken);
        Assert.Equal("Part", text.ToString(issue.Location.SourceSpan));
        Assert.Contains("takes the step 'lookup'", issue.GetMessage(), StringComparison.Ordinal);
    }

    private static void AssertStoredResultDiagnostic(Diagnostic[] issues, string expression, string requirements)
    {
        var issue = Assert.Single(issues, static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Equal("FOAM205", issue.Id);
        Assert.Equal(expression, Code(issue));
        Assert.Equal(
            $"'{expression}' in 'App.Read' requires {requirements}. "
                + "Foam checks the conditions of a step only where the composition calls it. "
                + "Call the step in the composition and check its result."
                + DiagnosticMessages.Docs("FOAM205"),
            issue.GetMessage());
    }

    private static string Code(Diagnostic issue)
        => issue
            .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(issue.Location.SourceSpan);

    private static CompilationTest CreateResultJob(string body, bool referenced, string member = "")
    {
        var child = body == "Erased" ? ", IStep<int> Erased" : "";
        var test = new CompilationTest(
            $$"""
            using System.IO;
            using Foam;
            using Library;
            using static Foam.Flow;

            namespace App;

            [Step] public sealed partial record Read(int Id, Items.Load Input{{child}})
            {
                private static readonly Items.Load Stored = new(1);
                private static readonly Items.Load[] Collection = [Stored];
                private static readonly Items.LoadHidden HiddenStep = new(1);
                private static readonly Items.LoadWith<int> Closed = new(1);
                private static readonly Items.LoadBoth Both = new(1);
                private static readonly Manual ManualStep = new();
                private Items.Load Property => Stored;

                private IStep<int> Execute() => {{body}};

                {{member}}
            }
            """,
            reference: referenced ? s_resultReference.Value : null);
        if (!referenced)
        {
            test.Add(ResultLibrary, "Library.cs");
        }
        return test;
    }
}
