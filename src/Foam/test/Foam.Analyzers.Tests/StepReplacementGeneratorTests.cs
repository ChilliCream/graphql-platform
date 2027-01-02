using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class StepReplacementGeneratorTests
{
    private const string Source = """
        using System.Threading;
        using System.Threading.Tasks;
        using Foam;
        using Model;
        using static Foam.Flow;
        using static Simple.SExtensions;

        namespace Model
        {
            public sealed record Project(int Id, string Name, bool IsReadOnly = false);
            public sealed record ProjectNotFound(int Id);
            public sealed record AccessDenied(int Id);

            public interface IProjects
            {
                ValueTask<Project?> FindAsync(int id, CancellationToken cancellationToken);
                ValueTask SaveAsync(Project project, CancellationToken cancellationToken);
            }
        }

        namespace Simple
        {
            [Step]
            public sealed partial record RenameProject(int Id, string Name)
            {
                private IStep<Project> Execute()
                    => from project in GetProjectById(Id)
                       where CanWrite(project)
                       from saved in SaveProject(project with { Name = Name })
                       select saved;
            }

            [Step]
            public sealed partial record ThreeSteps(int Value)
            {
                private IStep<int> Execute()
                    => from a in PlainS(Value)
                       from b in PlainS(a)
                       from c in PlainS(b)
                       select c;
            }

            [Step]
            public sealed partial record Mixed(int Id)
            {
                private IStep<int> Execute()
                    => from project in GetProjectById(Id)
                       from sum in new ThreeSteps(project.Id)
                       select sum;
            }

            public static partial class S
            {
                [Step]
                public sealed partial record GetProjectById(int Id)
                {
                    private async ValueTask<Result<Project>> Execute(IProjects projects, CancellationToken cancellationToken)
                        => await projects.FindAsync(Id, cancellationToken) is { } project
                            ? Ok(project)
                            : Error(new ProjectNotFound(Id));
                }

                [Step]
                public readonly partial record struct CanWrite(Project Project)
                {
                    private Result<Unit> Execute() => Project.IsReadOnly ? Error(new AccessDenied(Project.Id)) : Ok();
                }

                [Step]
                public sealed partial record SaveProject(Project Project)
                {
                    private async ValueTask<Project> Execute(IProjects projects, CancellationToken cancellationToken)
                    {
                        await projects.SaveAsync(Project, cancellationToken);
                        return Project;
                    }
                }

                [Step]
                public readonly partial record struct PlainS(int Value)
                {
                    private int Execute() => Value + 1;
                }
            }
        }
        """;

    [Fact]
    public async Task Generate_Should_RouteEveryCallThroughCallAsync_When_AStepCallsOtherSteps()
    {
        // act
        var run = new CompilationTest("#nullable enable\n" + Source).Run();

        // assert
        run.AssertValid();
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("inherited", ": Text", "private string Execute() => Value;", "")]
    [InlineData("same part", "", "private string Execute() => Replace(Value, \"a\", \"b\");", "")]
    [InlineData(
        "other part",
        "",
        "private string Execute() => Clean();",
        "private string Clean() => Replace(Value, \"a\", \"b\");")]
    [InlineData("body in the other part", "", "", "private string Execute() => Replace(Value, \"a\", \"b\");")]
    public void Generate_Should_LeaveReplaceOut_When_TheStepMeansAnotherReplace(
        string caseName,
        string baseType,
        string members,
        string otherMembers)
    {
        // arrange
        var test = CreateCleanText(baseType, members);
        test.Add(
            $$"""
            #nullable enable
            using static Shop.Text;
            namespace Shop;
            public sealed partial record CleanText { {{otherMembers}} }
            """,
            "CleanText.Other.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.True(ReadReplace(run).IsEmpty, caseName);
    }

    [Fact]
    public void Generate_Should_DropReplace_When_AnotherPartStartsToUseTheName()
    {
        // arrange
        const string part = "using static Shop.Text; namespace Shop; public partial record CleanText";
        var test = CreateCleanText("", "private string Execute() => Value;");
        test.Add(part + ";", "CleanText.Other.cs");
        var before = ReadReplace(test.Run()).Length;

        // act
        test.Replace("CleanText.Other.cs", part + " { private string Clean() => Replace(Value, Value, Value); }");
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal((1, 0), (before, ReadReplace(run).Length));
    }

    [Fact]
    public void Generate_Should_AddReplace_When_TheStepOnlyCallsReplaceOnAValue()
    {
        // act
        var run = CreateCleanText("", "private string Execute() => Value.Replace(\"a\", \"b\");").Run();

        // assert
        run.AssertValid();
        Assert.Single(ReadReplace(run));
    }

    [Fact]
    public void Generate_Should_KeepALocalApartFromTheCallFactory_When_TheAuthorPicksItsName()
    {
        // arrange
        const string composition = """

            namespace Simple
            {
                [Step]
                public sealed partial record Shadowed(int Value)
                {
                    private IStep<int> Execute()
                        => from Execute_Call_PlainS in PlainS(Value)
                           from second in PlainS(Execute_Call_PlainS)
                           select Execute_Call_PlainS + second;
                }
            }
            """;

        // act
        var run = new CompilationTest("#nullable enable\n" + Source + composition).Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData("new AccessDenied(step.Project.Id)")]
    [InlineData("default(Unit)")]
    [InlineData("new ProjectNotFound(1)", "CS0029", "CS4010")]
    public void Replace_Should_AcceptOnlyTheOutcomesOfTheStep_When_ATestReplacesIt(
        string outcome,
        params string[] expected)
    {
        // arrange
        var source =
            "#nullable enable\n"
            + Source
            + $$"""

                namespace Simple.Tests
                {
                    public static class Probe
                    {
                        public static StepReplacement Create() => S.CanWrite.Replace(async (step, _) => {{outcome}});
                    }
                }

                namespace Elsewhere
                {
                    using Simple;

                    public static class Probe
                    {
                        public static StepReplacement Create() => S.CanWrite.Replace(async (step, _) => {{outcome}});
                    }
                }
                """;

        // act
        var errors = new CompilationTest(source)
            .Run()
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(static error => error.Id)
            .Distinct()
            .Order(StringComparer.Ordinal);

        // assert
        Assert.Equal(expected, errors);
    }

    private static ImmutableArray<ISymbol> ReadReplace(RunResult run)
        => run.Output.GetTypeByMetadataName("Shop.CleanText")!.GetMembers("Replace");

    private static CompilationTest CreateCleanText(string baseType, string members)
        => new(
            $$"""
            #nullable enable
            using Foam;
            using static Shop.Text;
            namespace Shop;
            public record Text
            {
                public static string Replace(string value, string old, string other) => value.Replace(old, other);
            }
            [Step]
            public sealed partial record CleanText(string Value) {{baseType}}
            {
                {{members}}
            }
            """);
}
