namespace Foam.Analyzers.Tests;

public sealed class ReferencedGroupedWrapperProofTests
{
    [Theory]
    [InlineData("", false, "-")]
    [InlineData("Writable", true, "-")]
    [InlineData("Writable", false, "FOAM401")]
    [InlineData("Open", true, "-")]
    [InlineData("Open", false, "FOAM403")]
    public async Task Link_Should_PreserveTheResultAndProofs_When_TheReturnTypeIsWidened(
        string condition,
        bool prove,
        string issue)
    {
        // arrange
        var fixture = Create(condition, prove);
        var result =
            issue == OverloadObservation.None ? "tag Project/Project, Project { Id = 42 }" : OverloadObservation.None;

        // act
        var actual = await ReadAsync(fixture);

        // assert
        Assert.Equal(
            (issue, OverloadObservation.None, result),
            (actual.FoamDiagnostics, actual.CSharpErrors, actual.Ran));
        Assert.Equal(actual.CSharp, actual.Foam);
    }

    [Fact]
    public async Task Link_Should_RequireTheActualProof_When_OnlyTheRecoveredTypeIsProven()
    {
        // arrange
        var (test, _) = Create("Open", prove: true, proveOnlyRecoveredType: true);

        // act
        var result = test.Run();

        // assert
        var issue = Assert.Single(await result.AnalyzeAsync());
        Assert.Equal(("FOAM401", "global::Model.Project"), (issue.Id, issue.Properties["foam.fact"]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_Should_KeepTheActualError_When_TheCompetingStepHasTheSameValueType(bool split)
    {
        // arrange
        var (test, _) = Create("", prove: false, differentErrors: true);
        if (split)
        {
            test.Add("namespace App; public sealed partial record Run;", "Part.cs");
        }

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        var union = run.Output.GetTypeByMetadataName("App.Run+Error")!;
        var factory = Assert.Single(union.GetUnionCaseFactories());
        Assert.Equal("ActualError", Assert.Single(factory.Parameters).Type.Name);
    }

    private static Task<OverloadObservation> ReadAsync((CompilationTest Test, RunResult Library) fixture)
        => OverloadObservation.ReadAsync(
            fixture.Test,
            caller: "App.Run",
            entry: "new App.Run(new Model.Project(42))",
            library: fixture.Library,
            includeSuccessValue: true);

    private static (CompilationTest, RunResult) Create(
        string condition,
        bool prove,
        bool proveOnlyRecoveredType = false,
        bool differentErrors = false)
    {
        var requires = condition switch
        {
            "Writable" => "[Requires<Writable>] ",
            "Open" => "[Requires(nameof(T))] ",
            _ => ""
        };
        var proof =
            condition == "Writable" ? "Writable"
            : proveOnlyRecoveredType ? "Entity" : "Project";
        var actualCheck = proveOnlyRecoveredType
            ? """
                [Step] public sealed partial record CheckProject([Proves<Project>] Project Value)
                {
                    private void Execute()
                    {
                        if (Value.Id <= 0)
                        {
                            throw new System.InvalidOperationException("Expected a positive project ID.");
                        }
                    }
                }
                """
            : "";
        var sourceStep = differentErrors
            ? """
                [Step] public sealed partial record Load(Project Value)
                {
                    private Result<Project> Execute()
                        => Value.Id > 0 ? Flow.Ok(Value) : Flow.Error(new ActualError());
                }
                """
            : "[Step] public sealed partial record Load(Project Value) { private Project Execute() => Value; }";
        var otherStep = differentErrors
            ? """
                [Step] public sealed partial record Load(Project Value)
                {
                    private Result<Project> Execute()
                        => Value.Id > 0 ? Flow.Ok(Value) : Flow.Error(new OtherError());
                }
                """
            : "[Step] public sealed partial record Load(Entity Value) { private Entity Execute() => Value; }";
        var check = prove
            ? $$"""
                [Step] public sealed partial record Check([Proves<{{proof}}>] Project Value)
                {
                    private void Execute()
                    {
                        if (Value.Id <= 0)
                        {
                            throw new System.InvalidOperationException("Expected a positive project ID.");
                        }
                    }
                }
                """
            : "";
        var library = new CompilationTest(
            "using Foam; using Model;\n"
                + OverloadObservation.Model
                + $$"""
            namespace Wrappers
            {
                public sealed class Writable;
                {{Group($$"""
                    [Step] public sealed partial record Tagged<T, U>(IStep<T> Work, {{requires}}U Tag)
                    {
                        private IStep<T> Execute()
                            => Work.Map(v => Ran.Add("tag " + typeof(T).Name + "/" + typeof(U).Name, v));
                    }
                    """)}}
            }
            namespace Other
            {
                public sealed record OtherError;
                {{Group(otherStep)}}
            }
            """,
            "Library").Run();
        library.AssertValid();
        const string tagged = "Wrappers.S.Tagged(Leaves.S.Load(x), x)";
        var definition = new CompilationTest(
            $$"""
            using Foam;
            using Model;
            using Wrappers;
            using Leaves;
            using static Leaves.SExtensions;
            using static Wrappers.SExtensions;
            using static Other.SExtensions;
            namespace Leaves
            {
                public sealed record ActualError;
                {{Group(sourceStep + "\n" + check + "\n" + actualCheck)}}
            }
            namespace App
            {
                [Step] public sealed partial record Run(Project Value)
                {
                    private IStep<Entity> Execute() => Leaves.S.Load(Value)
                        .Then(x => {{(prove ? $"Leaves.S.Check(x).Then(_ => {tagged})" : tagged)}})
                        .Map(v => (Entity)v);
                }
            }
            """,
            reference: library.EmitReference());
        return (definition, library);
    }

    private static string Group(string step) => "public static partial class S { " + step + " }";
}
