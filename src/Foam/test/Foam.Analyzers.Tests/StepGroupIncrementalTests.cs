using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class StepGroupIncrementalTests
{
    [Fact]
    public void Generate_Should_ReuseTheOtherPlan_When_OneStepInAGroupIsEdited()
    {
        // arrange
        const string source = """
            using Foam;
            namespace Shop;
            public static partial class Clients
            {
                [Step] public sealed partial record First(int Id)
                {
                    private IStep<int> Execute() => Flow.Ok(Id).Map(value => value + 1);
                }
                [Step] public sealed partial record Second(int Id)
                {
                    private IStep<int> Execute() => Flow.Ok(Id).Map(value => value + 2);
                }
            }
            """;
        var test = new CompilationTest(source, withImplementationOutput: true);
        var before = test.Run();
        before.AssertValid();

        // act
        test.Replace("Steps.cs", source.Replace("value + 1", "value - 1", StringComparison.Ordinal));
        var edited = test.Run();
        var fresh = test.RunFresh();

        // assert
        edited.AssertValid();
        Assert.Equal(
            [
                ("Foam.PlanNodes.Shop.Clients.First.0.g.cs", IncrementalStepRunReason.Modified),
                ("Foam.PlanNodes.Shop.Clients.Second.0.g.cs", IncrementalStepRunReason.Cached)
            ],
            edited
                .Result.TrackedSteps["Foam.PlanFile"]
                .SelectMany(step => step.Outputs)
                .Select(output => (Hint: ((ValueTuple<PlanNodeEmissionInfo, string>)output.Value).Item2, output.Reason))
                .OrderBy(output => output.Hint, StringComparer.Ordinal));
        Assert.Equal(Sources(fresh), Sources(edited));
    }

    [Fact]
    public void Generate_Should_ReuseTheOtherPlans_When_APrivateStepBodyChanges()
    {
        // arrange
        const string source = """
            using Foam;
            namespace Shop;
            [Step] public sealed partial record Read(int Id)
            {
                private IStep<int> Execute() => new Find(Id);
                [Step] private sealed partial record Find(int Id)
                {
                    private IStep<int> Execute() => Flow.Ok(Id).Map(value => value + 1);
                }
            }
            [Step] public sealed partial record Other(int Id)
            {
                private IStep<int> Execute() => Flow.Ok(Id).Map(value => value + 2);
            }
            """;
        var test = new CompilationTest(source, withImplementationOutput: true);
        test.Run().AssertValid();

        // act
        test.Replace("Steps.cs", source.Replace("value + 1", "value - 1", StringComparison.Ordinal));
        var edited = test.Run();

        // assert
        edited.AssertValid();
        Assert.Equal(
            [
                ("Foam.PlanNodes.Shop.Other.0.g.cs", IncrementalStepRunReason.Cached),
                ("Foam.PlanNodes.Shop.Read.0.g.cs", IncrementalStepRunReason.Cached),
                ("Foam.PlanNodes.Shop.Read.Find.0.g.cs", IncrementalStepRunReason.Modified)
            ],
            edited
                .Result.TrackedSteps["Foam.PlanFile"]
                .SelectMany(step => step.Outputs)
                .Select(output => (Hint: ((ValueTuple<PlanNodeEmissionInfo, string>)output.Value).Item2, output.Reason))
                .OrderBy(output => output.Hint, StringComparer.Ordinal));
        Assert.Equal(Sources(test.RunFresh()), Sources(edited));
    }

    [Fact]
    public void Generate_Should_ClearFOAM101_When_AContainerInAnotherFileBecomesPartial()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            namespace Shop;
            public partial class Clients
            {
                [Step] public sealed partial record GetById(int Id) { private int Execute() => Id; }
            }
            """,
            withImplementationOutput: true);
        test.Add("namespace Shop; public class Clients { }", "Clients.cs");
        var before = test.Run();

        // act
        test.Replace("Clients.cs", "namespace Shop; public partial class Clients { }");
        var edited = test.Run();
        var fresh = test.RunFresh();

        // assert
        Assert.Equal("FOAM101", Assert.Single(before.GeneratorDiagnostics).Id);
        edited.AssertValid();
        edited.EmitReference();
        Assert.Equal(Sources(fresh), Sources(edited));
    }

    [Fact]
    public void Generate_Should_UpdateVisibilityChecks_When_TheStepMarkerChangesInAnotherFile()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            public partial record Read
            {
                [Step] public sealed partial record Find { private int Execute() => 1; }
            }
            """,
            withImplementationOutput: true);
        const string container = "using Foam; {0} public partial record Read { private int Execute() => 1; }";
        test.Add(container.Replace("{0}", "", StringComparison.Ordinal), "Read.cs");
        test.Run().AssertValid();

        // act
        test.Replace("Read.cs", container.Replace("{0}", "[Step]", StringComparison.Ordinal));
        var rejected = test.Run();
        test.Replace("Read.cs", container.Replace("{0}", "", StringComparison.Ordinal));
        var restored = test.Run();

        // assert
        Assert.Equal("FOAM101", Assert.Single(rejected.GeneratorDiagnostics).Id);
        restored.AssertValid();
        Assert.Equal(Sources(test.RunFresh()), Sources(restored));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Generate_Should_UpdateScopeChecks_When_TheGroupAttributeChangesInAnotherFile(bool addPart)
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            namespace Shop;

            public sealed class WriteScope;
            public static partial class Clients
            {
                [Step] public sealed partial record Delete(int Id) { private int Execute() => Id; }
            }
            [Step] public sealed partial record Run(int Id)
            {
                private IStep<int> Execute() => new Clients.Delete(Id);
            }
            """,
            withImplementationOutput: true);
        const string group = "namespace Shop; public static partial class Clients { }";
        const string requiredGroup =
            "namespace Shop; [Foam.Requires<WriteScope>] public static partial class Clients { }";
        if (!addPart)
        {
            test.Add(group, "Clients.cs");
        }

        var original = test.Run();

        // act
        if (addPart)
        {
            test.Add(requiredGroup, "Clients.cs");
        }
        else
        {
            test.Replace("Clients.cs", requiredGroup);
        }

        var required = test.Run();
        var fresh = test.RunFresh();
        if (addPart)
        {
            test.Remove("Clients.cs");
        }
        else
        {
            test.Replace("Clients.cs", group);
        }

        var restored = test.Run();
        var freshRestored = test.RunFresh();

        // assert
        original.AssertValid();
        Assert.Equal("FOAM501", Assert.Single(required.GeneratorDiagnostics).Id);
        Assert.Equal(
            required.GeneratorDiagnostics.Select(issue => issue.ToString()),
            fresh.GeneratorDiagnostics.Select(issue => issue.ToString()));
        Assert.Equal(Sources(fresh), Sources(required));
        restored.AssertValid();
        freshRestored.AssertValid();
        Assert.Equal(Sources(freshRestored), Sources(restored));
    }

    [Fact]
    public void Link_Should_UpdateTheCallerError_When_AGroupedStepChangesItsError()
    {
        // arrange
        var test = CreateCaller();
        var before = test.Run();

        // act
        test.Replace("Group.cs", Group.Replace("new Missing()", "new Deleted()", StringComparison.Ordinal));
        var edited = test.Run();

        // assert
        before.AssertValid();
        edited.AssertValid();
        Assert.Equal(["Shop.Missing"], ReadErrors(before));
        Assert.Equal(["Shop.Deleted"], ReadErrors(edited));
        Assert.Equal(Sources(test.RunFresh()), Sources(edited));
    }

    [Fact]
    public void Link_Should_RestoreTheCall_When_TheGroupIsRenamedAndRenamedBack()
    {
        // arrange
        var test = CreateCaller();
        var before = test.Run();

        // act
        test.Replace("Group.cs", Group.Replace("Clients", "Accounts", StringComparison.Ordinal));
        var renamed = test.Run();
        test.Replace("Group.cs", Group);
        var restored = test.Run();

        // assert
        before.AssertValid();
        Assert.Equal(["FOAM210"], renamed.GeneratorDiagnostics.Select(static diagnostic => diagnostic.Id));
        restored.AssertValid();
        Assert.Equal(Sources(before), Sources(restored));
    }

    private const string Group = """
        using Foam;
        namespace Shop;
        public sealed record Missing;
        public sealed record Deleted;
        public static partial class Clients
        {
            [Step] public sealed partial record GetById(int Id)
            {
                private Result<int> Execute() => Flow.Error(new Missing());
            }
        }
        """;

    private static IEnumerable<string>? ReadErrors(RunResult result)
        => result
            .Output.GetTypeByMetadataName("App.Read+Error")
            ?.GetUnionCaseFactories()
            .SelectMany(static factory => factory.Parameters)
            .Select(static parameter => parameter.Type.ToDisplayString());

    private static IEnumerable<(string Hint, string Text)> Sources(RunResult result)
        => result
            .Result.GeneratedSources.Select(source => (source.HintName, source.SourceText.ToString()))
            .OrderBy(source => source.HintName, StringComparer.Ordinal);

    private static CompilationTest CreateCaller()
    {
        var test = new CompilationTest(
            """
            using Foam;
            using Shop;
            namespace App;
            [Step] public sealed partial record Read(int Id)
            {
                private IStep<int> Execute() => Clients.GetById(Id);
            }
            """,
            withImplementationOutput: true);
        test.Add(Group, "Group.cs");
        return test;
    }
}
