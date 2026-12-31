using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class AnonymousPlanValueTests
{
    private const string Sources = """
        using Foam;
        using static Foam.Flow;
        namespace Projects;

        public sealed record Project(string Name);
        public sealed record Missing;

        public static partial class S
        {
            [Step] public sealed partial record Find(int Id)
            {
                private Result<Project> Execute() => Id == 0 ? Error(new Missing()) : Ok(new Project("A"));
            }
            [Step] public sealed partial record FindMaybe(int Id)
            {
                private Project? Execute() => Id == 0 ? null : new("A");
            }
            [Step] public sealed partial record Keep<T>(IStep<T> Body)
            {
                private IStep<T> Execute() => Body;
            }
            [Step] public sealed partial record Mark
            {
                private void Execute() { }
            }
        }
        """;

    private static readonly string[] s_shapes = ["direct", "conditional", "array", "generic", "tuple"];
    private static readonly string[] s_syntaxes = ["map", "let", "select"];
    private static readonly Lazy<MetadataReference> s_reference = new(() =>
        new CompilationTest(Sources, "Projects").Run().EmitReference()
    );

    public static IEnumerable<TheoryDataRow<string, string, string, bool>> Cases()
    {
        foreach (var shape in s_shapes)
        {
            foreach (var syntax in s_syntaxes)
            {
                foreach (
                    var consumer in new[] { "Map", "Then", "Do", "Finally", "OrElse", "ForEach", "Using", "wrapper" })
                {
                    yield return new(shape, syntax, consumer, false);
                    yield return new(shape, syntax, consumer, true);
                }
            }
        }
    }

    public static MatrixTheoryData<string, string, bool> BoxedCases => new(s_shapes, s_syntaxes, [false, true]);

    public static MatrixTheoryData<string, string, bool, bool> LiftCases
        => new(s_shapes, s_syntaxes, [false, true], [false, true]);

    [Theory]
    [MemberData(nameof(LiftCases))]
    public async Task Generate_Should_CheckTheProjectionType_When_ABranchContainsThePlan(
        string shape,
        string syntax,
        bool imported,
        bool anonymous)
    {
        // arrange
        var value = Value(shape, "p", anonymous);
        var projection = Projection(syntax, value);
        var branch = $"Id == 0 ? {projection}.Map(x => Measure(x)) : Ok(0)";
        var body = syntax == "map" ? branch : $"from result in {branch} select result";
        var test = Compile(body, imported, "int");

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        await AssertProjectionAsync(run, anonymous, value);
    }

    [Theory]
    [MemberData(nameof(LiftCases))]
    public async Task Generate_Should_CheckTheProjectionType_When_IfNullConsumesTheValue(
        string shape,
        string syntax,
        bool imported,
        bool anonymous)
    {
        // arrange
        var value = Value(shape, "p", anonymous);
        value = shape switch
        {
            "conditional" => value,
            "tuple" => $"OptionalTuple({value})",
            _ => $"Optional({value})"
        };
        var body = Projection(syntax, value) + ".IfNull(() => Error(new Missing())).Map(x => Measure(x))";
        var test = Compile(body, imported, "int");

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        await AssertProjectionAsync(run, anonymous, value);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Generate_Should_CheckTheProjectionType_When_IfNullFollowsANullableMap(
        bool imported,
        bool anonymous)
    {
        // arrange
        var projection = anonymous ? "p is null ? null : new { p.Name }" : "p is null ? null : new Project(p.Name)";
        var test = Compile(
            $"FindMaybe(Id).Map(p => {projection}).IfNull(() => Error(new Missing())).Map(p => p.Name.Length)",
            imported,
            "int");

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        await AssertProjectionAsync(run, anonymous, projection);
    }

    [Theory]
    [InlineData("Find(Id).Map(p => new { p.Name }.Name)", false)]
    [InlineData("Find(Id).Map(p => new { p.Name }.Name)", true)]
    [InlineData("FindMaybe(Id).IfNull(() => Error(new Named(new { Id }.Id.ToString()))).Map(p => p.Name)", false)]
    [InlineData("FindMaybe(Id).IfNull(() => Error(new Named(new { Id }.Id.ToString()))).Map(p => p.Name)", true)]
    public async Task Generate_Should_AllowAnAnonymousValue_When_TheLambdaDoesNotReturnIt(string body, bool imported)
    {
        // arrange
        var test = Compile(body, imported, "string");

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        Assert.Empty(await run.AnalyzeAsync());
        run.AssertValid();
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Generate_Should_ReportAnAnonymousPlanValue_When_TheTypeMustBeNamed(
        string shape,
        string syntax,
        string consumer,
        bool imported)
    {
        // arrange
        var source = Projection(syntax, Value(shape, "p"));
        var body = consumer switch
        {
            "Map" => source + ".Map(x => Measure(x))",
            "Then" => source + ".Then(x => Ok(Measure(x)))",
            "Do" => source + ".Do(x => Mark()).Map(x => Measure(x))",
            "Finally" => source + ".Finally(Mark()).Map(x => Measure(x))",
            "OrElse" => source
                + $".OrElse(e => e switch {{ Missing => Ok({Value(shape, "new Project(\"B\")")}), _ => e }})"
                + ".Map(x => Measure(x))",
            "ForEach" => source
                + ".Then(x => ForEach(new[] { x }, item => Ok(Measure(item))).Map(items => items.Length))",
            "Using" => $"Using({source}, x => Ok(Measure(x)), x => Mark())",
            _ => $"Keep({source}).Map(x => Measure(x))"
        };
        var test = Compile(body, imported, "int");

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        await AssertAnonymousTypeAsync(run);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_ReportTheProjection_When_ASecondMapConsumesAnAnonymousValue(bool imported)
    {
        // arrange
        var test = Compile(
            "FindMaybe(Id).Map(p => p is null ? null : new { p.Name }).Map(p => p?.Name.Length ?? 0)",
            imported,
            "int");

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        await AssertAnonymousTypeAsync(run);
    }

    [Theory]
    [MemberData(nameof(BoxedCases))]
    public async Task Generate_Should_AllowAnAnonymousExpression_When_TheLastValueIsDeclaredAsObject(
        string shape,
        string syntax,
        bool imported)
    {
        // arrange
        var value = Value(shape, "p");
        if (shape == "conditional")
        {
            value = $"(object?)({value}) ?? new object()";
        }

        var test = Compile(Projection(syntax, value, boxed: true), imported, "object");

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        Assert.Empty(await run.AnalyzeAsync());
        run.AssertValid();
    }

    [Theory]
    [InlineData("Find(Id).Map(p => new { p.Name }.Name.Length)", false)]
    [InlineData("Find(Id).Map(p => new { p.Name }.Name.Length)", true)]
    [InlineData("Keep(Find(Id).Map(p => new Named(p.Name))).Map(p => p.Text.Length)", false)]
    [InlineData("Keep(Find(Id).Map(p => new Named(p.Name))).Map(p => p.Text.Length)", true)]
    public async Task Generate_Should_AllowThePlan_When_AllSlotTypesCanBeNamed(string body, bool imported)
    {
        // arrange
        var test = Compile(body, imported, "int");

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        Assert.Empty(await run.AnalyzeAsync());
        run.AssertValid();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_ReportTheProjection_When_DoTakesAnAnonymousStep(bool imported)
    {
        // arrange
        var test = Compile("Ok(0).Do(Find(Id).Map(p => new { p.Name }))", imported, "int");

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        await AssertAnonymousTypeAsync(run);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Generate_Should_EmitThePlan_When_DoDiscardsAnAnonymousValue(bool imported)
    {
        // arrange
        var test = Compile(
            "Find(Id).Map(p => p.Name.Length).Do(x => Find(Id).Map(p => new { p.Name }))",
            imported,
            "int");

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        run.AssertValid();
    }

    private static async Task AssertProjectionAsync(RunResult run, bool anonymous, string projection)
    {
        if (anonymous)
        {
            await AssertAnonymousTypeAsync(run, projection);
            return;
        }

        Assert.Empty(await run.AnalyzeAsync());
        run.AssertValid();
    }

    private static async Task AssertAnonymousTypeAsync(RunResult run, string? projection = null)
    {
        var issue = Assert.Single(await run.AnalyzeAsync(), static issue => issue.Severity == DiagnosticSeverity.Error);
        Assert.Equal("FOAM222", issue.Id);
        var tree = run.Input.SyntaxTrees.Single(static candidate => candidate.FilePath == "Steps.cs");
        Assert.Equal(tree.FilePath, issue.Location.GetLineSpan().Path);
        var site = tree.GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan);
        if (projection is null)
        {
            Assert.Contains("new {", site, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(projection, site);
        }
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static issue => issue.Severity == DiagnosticSeverity.Error));
    }

    private static string Projection(string syntax, string value, bool boxed = false)
        => syntax switch
        {
            "map" => boxed ? $"Find(Id).Map<Project, object>(p => {value})" : $"Find(Id).Map(p => {value})",
            "let" => boxed
                ? $"(from p in Find(Id) let x = (object)({value}) select x)"
                : $"(from p in Find(Id) let x = {value} select x)",
            _ => boxed ? $"(from p in Find(Id) select (object)({value}))" : $"(from p in Find(Id) select {value})"
        };

    private static string Value(string shape, string project, bool anonymous = true)
    {
        var value = anonymous ? $"new {{ Text = {project}.Name }}" : $"new Named({project}.Name)";
        return shape switch
        {
            "conditional" => $"{project}.Name.Length > 0 ? {value} : null",
            "array" => $"new[] {{ {value} }}",
            "generic" => $"ListOf({value})",
            "tuple" => $"({value}, 1)",
            _ => value
        };
    }

    private static CompilationTest Compile(string body, bool imported, string result)
    {
        var test = new CompilationTest(
            $$"""
            using System.Collections.Generic;
            using Foam;
            using Projects;
            using static Foam.Flow;
            using static Projects.SExtensions;
            namespace Application;

            public sealed record Named(string Text);

            [Step] public sealed partial record Report(int Id)
            {
                private IStep<{{result}}> Execute() => {{body}};

                private static int Measure<T>(T value) => 1;
                private static List<T> ListOf<T>(T value) => [value];
                private static T? Optional<T>(T value) where T : class => value;
                private static T? OptionalTuple<T>(T value) where T : struct => value;
            }
            """,
            reference: imported ? s_reference.Value : null);
        if (!imported)
        {
            test.Add(Sources, "Projects.cs");
        }
        return test;
    }
}
