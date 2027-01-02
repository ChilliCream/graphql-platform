namespace Foam.Analyzers.Tests;

public sealed partial class OverloadTests
{
    private const string ProjectSteps = """
        using Model;
        namespace Projects
        {
            using Foam;
            using static Foam.Flow;
            public sealed record ProjectDenied(int Id);
            public static partial class S
            {
                [Step] public readonly partial record struct GetProjectById(int Id)
                {
                    private Result<Project> Execute() => Ok(new Project(Id, "ann"));
                }
                [Step] public readonly partial record struct RenameProject([Requires<Writable>] Project Project)
                {
                    private Result<int> Execute() => Ok(Project.Id);
                }
                [Step] public sealed partial record CanWrite(Session Session, [Ensures<Writable>] Project Project)
                {
                    private bool IsWritable([Proves<Writable>] Project project) => Session.User == Ran.Add("Projects.S.CanWrite", project).Owner;

                    private IStep<Unit> Execute()
                        => IsWritable(Project)
                            ? Ok()
                            : Error(new ProjectDenied(Project.Id));
                }
                [Step] public readonly partial record struct Audit(Session Session)
                {
                    private Result<Unit> Execute() => Ok();
                }
            }
        }
        """;

    private const string InitiativeSteps = """
        using Model;
        namespace Initiatives
        {
            using Foam;
            using static Foam.Flow;
            public sealed record InitiativeDenied(int Id);
            public static partial class S
            {
                [Step] public readonly partial record struct GetInitiativeById(int Id)
                {
                    private Result<Initiative> Execute() => Ok(new Initiative(Id, "ann"));
                }
                [Step]
                public sealed partial record CanWrite(Session Session, [Ensures<Writable>] Initiative Initiative)
                {
                    private bool IsWritable([Proves<Writable>] Initiative initiative) => Session.User == Ran.Add("Initiatives.S.CanWrite", initiative).Owner;

                    private IStep<Unit> Execute()
                        => IsWritable(Initiative)
                            ? Ok()
                            : Error(new InitiativeDenied(Initiative.Id));
                }
                [Step] public readonly partial record struct Audit(Session Session)
                {
                    private Result<Unit> Execute() => Ok();
                }
            }
        }
        """;

    private const string WriteModel = """
        namespace Model;
        public sealed record Session(string User);
        public record Project(int Id, string Owner);
        public sealed record OwnedProject(int Id) : Project(Id, "ann");
        public sealed record Initiative(int Id, string Owner);
        public sealed class Writable;
        public static class Ran
        {
            public static readonly System.Collections.Generic.List<string> Steps = [];
            public static T Add<T>(string step, T value) { Steps.Add(step); return value; }
        }
        """;

    private const string GlobalImports =
        "global using static Projects.SExtensions;\nglobal using static Initiatives.SExtensions;";

    private const string Rename = """
        from p in Projects.S.GetProjectById(1)
        from i in Initiatives.S.GetInitiativeById(2)
        where CanWrite(Session, p)
        where CanWrite(Session, i)
        from r in Projects.S.RenameProject(p)
        select r
        """;

    private const string ProjectThenInitiative =
        "Projects.S.GetProjectById, Initiatives.S.GetInitiativeById, Projects.S.CanWrite, Initiatives.S.CanWrite, "
        + "Projects.S.RenameProject";

    private const string Ann = "new App.Case(new Model.Session(\"ann\"))";
    private const string BothChecks = "Projects.S.CanWrite, Initiatives.S.CanWrite";

    [Theory]
    // Both imports are global.
    [InlineData(GlobalImports, "", "")]
    // Both imports are at the top of the file.
    [InlineData("", "using static Projects.SExtensions;\nusing static Initiatives.SExtensions;", "")]
    // C# reads a global import and an import at the top of the file as one scope.
    [InlineData("global using static Projects.SExtensions;", "using static Initiatives.SExtensions;", "")]
    // Both imports are inside the namespace.
    [InlineData("", "", "using static Projects.SExtensions;\nusing static Initiatives.SExtensions;")]
    public async Task Link_Should_ChooseTheStep_When_TwoNamespacesHaveTheSameStepName(
        string globalImports,
        string fileImports,
        string namespaceImports)
    {
        // arrange
        var test = CreateWrite(Rename, globalImports, fileImports, namespaceImports);

        // act
        var observation = await OverloadObservation.ReadAsync(test, "App.Case", Ann);

        // assert
        AssertChosen(ProjectThenInitiative, BothChecks, observation);
    }

    [Theory]
    [InlineData("p", "Projects.S.CanWrite, ProjectDenied { Id = 1 }")]
    [InlineData("i", "Initiatives.S.CanWrite, InitiativeDenied { Id = 2 }")]
    public async Task Link_Should_FailWithTheErrorOfTheChosenStep_When_ItRejects(string value, string expected)
    {
        // arrange
        var test = CreateWrite(
            $"from p in Projects.S.GetProjectById(1) from i in Initiatives.S.GetInitiativeById(2) where CanWrite(Session, {value}) select 1");

        // act
        var observation = await OverloadObservation.ReadAsync(
            test,
            "App.Case",
            "new App.Case(new Model.Session(\"bob\"))");

        // assert
        Assert.Equal(expected, observation.Ran);
    }

    [Fact]
    public async Task Link_Should_RequireTheCondition_When_OnlyTheOtherStepWasChecked()
    {
        // arrange
        var test = CreateWrite(Rename.Replace("where CanWrite(Session, p)", "", StringComparison.Ordinal));

        // act
        var observation = await OverloadObservation.ReadAsync(test, "App.Case");

        // assert
        Assert.Equal(["FOAM401", "-"], [observation.FoamDiagnostics, observation.CSharpErrors]);
    }

    [Fact]
    public async Task Link_Should_ReportAmbiguity_When_BothStepsHaveTheSameInputs()
    {
        // arrange
        var test = CreateWrite("from a in Audit(Session) select 1");

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var observation = await OverloadObservation.ReadAsync(test, "App.Case");

        // assert
        Assert.Equal(["FOAM202", "CS0121"], [observation.FoamDiagnostics, observation.CSharpErrors]);
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("Initiatives.S.Audit;Projects.S.Audit", issue.Properties["foam.candidates"]);
        Assert.Contains(
            "'global::Initiatives.S.Audit(Session)', 'global::Projects.S.Audit(Session)'",
            issue.GetMessage(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Link_Should_BuildTheAdvice_When_BothStepsHaveTheSameInputs()
    {
        // arrange
        var test = CreateWrite(
            "from a in global::Initiatives.S.Audit(Session) " + "from b in global::Projects.S.Audit(Session) select 1");

        // act
        var observation = await OverloadObservation.ReadAsync(test, "App.Case", Ann);

        // assert
        AssertChosen("Initiatives.S.Audit, Projects.S.Audit", OverloadObservation.None, observation);
    }

    [Theory]
    [InlineData(
        "from p in Projects.S.GetProjectById(1) from i in Initiatives.S.GetInitiativeById(2) select CanWrite(Session, p)",
        "Projects")]
    [InlineData(
        "from p in Projects.S.GetProjectById(1) from i in Initiatives.S.GetInitiativeById(2) select CanWrite(Session, i)",
        "Initiatives")]
    [InlineData(
        "from p in Projects.S.GetProjectById(1) from i in Initiatives.S.GetInitiativeById(2) select Ok(CanWrite(Session, p))",
        "Projects")]
    [InlineData(
        "from p in Projects.S.GetProjectById(1) from i in Initiatives.S.GetInitiativeById(2) select Ok(CanWrite(Session, i))",
        "Initiatives")]
    public async Task Link_Should_AgreeWithCSharp_When_TheSelectClauseCallsAStep(string body, string chosen)
    {
        // arrange
        var test = CreateWrite(body, result: "Unit");

        // act
        var observation = await OverloadObservation.ReadAsync(test, "App.Case", Ann);

        // assert
        var check = chosen + ".S.CanWrite";
        AssertChosen("Projects.S.GetProjectById, Initiatives.S.GetInitiativeById, " + check, check, observation);
    }

    [Theory]
    [InlineData("Projects")]
    [InlineData("Initiatives")]
    public async Task Link_Should_ChooseTheStep_When_TheCallerIsInOneOfTheNamespaces(string ns)
    {
        // arrange
        var test = CreateWrite("from a in Flow.Ok(1) select a");
        test.Add(
            DeclareCase(Rename).Replace("namespace App", "namespace " + ns, StringComparison.Ordinal),
            "Inside.cs");

        // act
        var observation = await OverloadObservation.ReadAsync(
            test,
            ns + ".Case",
            Ann.Replace("App", ns, StringComparison.Ordinal));

        // assert
        AssertChosen(ProjectThenInitiative, BothChecks, observation);
    }

    [Theory]
    [InlineData("Projects.S.CanWrite", "Initiatives.S.CanWrite")]
    [InlineData("Initiatives.S.CanWrite", "Projects.S.CanWrite")]
    public async Task Replace_Should_ReplaceOnlyThatStep_When_AnotherNamespaceHasTheSameStepName(
        string replaced,
        string remaining)
    {
        // arrange
        var test = CreateWrite(Rename);

        // act
        var observation = await OverloadObservation.ReadAsync(
            test,
            "App.Case",
            Ann,
            runtime: $"new Foam.StepRuntime({replaced}.Replace(static (step, context) => new(default(Foam.Unit))))");

        // assert
        Assert.Equal(remaining, observation.Ran);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_Should_ChooseTheStep_When_TheStepsAreReferenced(bool isOneLocal)
    {
        // arrange
        var library = CreateLibrary(
            isOneLocal ? ProjectSteps : ProjectSteps + InitiativeSteps.Replace("using Model;", ""));
        var test = new CompilationTest(DeclareCase(Rename), reference: library.EmitReference());
        test.Add(GlobalImports, "Imports.cs");
        if (isOneLocal)
        {
            test.Add(InitiativeSteps, "Initiatives.cs");
        }

        // act
        var observation = await OverloadObservation.ReadAsync(test, "App.Case", Ann, library);

        // assert
        AssertChosen(ProjectThenInitiative, BothChecks, observation);
    }

    [Theory]
    [InlineData(true, "Friends.S.CanWrite")]
    [InlineData(false, "Projects.S.CanWrite")]
    public async Task Link_Should_IncludeAnInternalStep_When_ItsProjectIsAFriend(bool isFriend, string expected)
    {
        // arrange
        var library = CreateLibrary(
            ProjectSteps
                + """

                namespace Friends
                {
                    using Foam;
                    public static partial class S
                    {
                        [Step] internal sealed partial record CanWrite(Session Session, OwnedProject Project)
                        {
                            private Result<Unit> Execute() => Flow.Ok(Ran.Add("Friends.S.CanWrite", default(Unit)));
                        }
                    }
                }
                """,
            isFriend ? "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Consumer\")]\n" : "");
        var test = new CompilationTest(
            DeclareCase(
                "from p in Ok(new OwnedProject(1)) where CanWrite(Session, p) select 1",
                "using static Friends.SExtensions;"),
            reference: library.EmitReference());
        test.Add("global using static Projects.SExtensions;", "Imports.cs");

        // act
        var observation = await OverloadObservation.ReadAsync(test, "App.Case", Ann, library);

        // assert
        AssertChosen(expected, expected, observation);
    }

    [Theory]
    [InlineData("Transaction(", ")")]
    [InlineData("(", ").Transaction()")]
    public async Task Link_Should_ChooseTheStep_When_AReferencedGenericWrapperContainsTheQuery(
        string before,
        string after)
    {
        // arrange
        var library = CreateLibrary(
            ProjectSteps
                + """

                namespace Shared
                {
                    using Foam;
                    public static partial class S
                    {
                        [Step] public sealed partial record Transaction<T>(IStep<T> Next)
                        {
                            private IStep<T> Execute() => Next;
                        }
                    }
                }
                """);
        var test = new CompilationTest(
            DeclareCase(before + Rename + after, "using Shared;\nusing static Shared.SExtensions;"),
            reference: library.EmitReference());
        test.Add(InitiativeSteps, "Initiatives.cs");
        test.Add(GlobalImports, "Imports.cs");

        // act
        var observation = await OverloadObservation.ReadAsync(test, "App.Case", Ann, library);

        // assert
        AssertChosen("Shared.S.Transaction`1, " + ProjectThenInitiative, BothChecks, observation);
    }

    [Fact]
    public async Task Link_Should_ChooseTheStep_When_TheCallerIsAMochaMessage()
    {
        // arrange
        var test = new CompilationTest(WriteModel, withMocha: true);
        test.Add(ProjectSteps, "Projects.cs");
        test.Add(InitiativeSteps, "Initiatives.cs");
        test.Add(GlobalImports, "Imports.cs");
        test.Add(
            DeclareCase(Rename).Replace("(Session Session)", "(Session Session) : Mocha.Mediator.IQuery<Case.Result>"),
            "Case.cs");

        // act
        var observation = await OverloadObservation.ReadAsync(test, "App.Case");
        var error = test.Run().Output.GetTypeByMetadataName("App.Case+Error")!;

        // assert
        AssertChosen(ProjectThenInitiative, OverloadObservation.None, observation);
        Assert.Equal(
            ["InitiativeDenied", "ProjectDenied"],
            error
                .GetUnionCaseFactories()
                .SelectMany(static factory => factory.Parameters)
                .Select(static parameter => parameter.Type.Name)
                .Order());
    }

    private static RunResult CreateLibrary(string steps, string attributes = "")
    {
        // A using directive has to come before every declaration of the file.
        var library = new CompilationTest(steps, "Library");
        library.Add(attributes + WriteModel, "Model.cs");
        var run = library.Run();
        run.AssertValid();
        return run;
    }

    private static CompilationTest CreateWrite(
        string body,
        string globalImports = GlobalImports,
        string fileImports = "",
        string namespaceImports = "",
        string result = "int")
    {
        var test = new CompilationTest(WriteModel);
        test.Add(ProjectSteps, "Projects.cs");
        test.Add(InitiativeSteps, "Initiatives.cs");
        test.Add(globalImports, "Imports.cs");
        test.Add(DeclareCase(body, fileImports, namespaceImports, result), "Case.cs");
        return test;
    }

    private static string DeclareCase(
        string body,
        string fileImports = "",
        string namespaceImports = "",
        string result = "int")
        => $$"""
            using Foam;
            using Model;
            using static Foam.Flow;
            using Projects;
            {{(body.Contains("Initiatives.S.", StringComparison.Ordinal) ? "using Initiatives;" : "")}}
            {{fileImports}}
            namespace App;
            {{namespaceImports}}
            [Step] public sealed partial record Case(Session Session)
            {
                private IStep<{{result}}> Execute() => {{body}};
            }
            """;

    private static void AssertChosen(string steps, string ran, OverloadObservation observation)
        => Assert.Equal(new OverloadObservation(steps, steps, ran, "-", "-").ToString(), observation.ToString());
}
