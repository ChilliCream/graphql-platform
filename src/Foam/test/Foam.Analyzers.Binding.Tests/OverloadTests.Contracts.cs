using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed partial class OverloadTests
{
    private const string ReadSteps = """
        #nullable enable
        using Foam;
        using static Foam.Flow;

        namespace Memory
        {
            public sealed record Session(bool IsAllowed);
            public sealed class Readable;
            public sealed class Tenant;
        }

        namespace Projects
        {
            using Memory;
            public sealed record ProjectModel(int Id);
            public sealed record ProjectDenied(int Id);

            public static partial class S
            {
                [Step] public sealed partial record CanRead(Session Session, [Ensures<Readable>] ProjectModel Project)
                {
                    private bool IsReadable([Proves<Readable>] ProjectModel project) => Model.Ran.Add("Projects.CanRead", Session).IsAllowed;

                    private IStep<Unit> Execute()
                        => IsReadable(Project)
                            ? Ok()
                            : Error(new ProjectDenied(Project.Id));
                }

                [Step] public readonly partial record struct GetProject(int Id)
                {
                    private Result<ProjectModel> Execute() => Ok(new ProjectModel(Id));
                }

                [Step] public readonly partial record struct GetProjectEntries([Requires<Readable>] ProjectModel Project)
                {
                    private Result<int> Execute() => Ok(Project.Id);
                }
            }
        }

        namespace Initiatives
        {
            using Memory;
            public sealed record InitiativeModel(int Id);
            public sealed record InitiativeDenied(int Id);

            public static partial class S
            {
                [Step] public readonly partial record struct CanRead(Session Session, INPUT InitiativeModel Initiative)
                {
                    private Result<Unit> Execute(SCOPE)
                        => Model.Ran.Add("Initiatives.CanRead", Session).IsAllowed
                            ? Ok()
                            : Error(new InitiativeDenied(Initiative.Id));
                }

                [Step] public readonly partial record struct GetInitiative(int Id)
                {
                    private Result<InitiativeModel> Execute() => Ok(new InitiativeModel(Id));
                }

                [Step]
                public readonly partial record struct GetInitiativeEntries([Requires<Readable>] InitiativeModel Initiative)
                {
                    private Result<int> Execute() => Ok(Initiative.Id);
                }
            }
        }
        """;

    private const string ReadProject =
        "from p in GetProject(Id) where CanRead(Session, p) from entries in GetProjectEntries(p) select entries";

    private const string ReadInitiative =
        "from i in GetInitiative(Id) where CanRead(Session, i) from entries in GetInitiativeEntries(i) select entries";

    [Theory]
    [InlineData("[Proves<Readable>]", "", ReadProject, "ProjectDenied", "-", "Projects.CanRead")]
    [InlineData("[Proves<Readable>]", "", ReadInitiative, "InitiativeDenied", "-", "Initiatives.CanRead")]
    [InlineData(
        "[Proves<Readable>]",
        "",
        "GetProject(Id).Do(p => CanRead(Session, p)).Then(p => GetProjectEntries(p))",
        "ProjectDenied",
        "-",
        "Projects.CanRead")]
    [InlineData(
        "[Proves<Readable>]",
        "",
        "from p in GetProject(Id) from entries in GetProjectEntries(p) select entries",
        "",
        "FOAM401",
        "-")]
    // The other step of this name establishes the condition, the chosen one does not.
    [InlineData("", "", ReadInitiative, "InitiativeDenied", "FOAM403", "-")]
    // The other step of this name needs a resource, the chosen one does not.
    [InlineData("", "[Scoped] Tenant tenant", ReadProject, "ProjectDenied", "-", "Projects.CanRead")]
    [InlineData("[Proves<Readable>]", "[Scoped] Tenant tenant", ReadInitiative, "InitiativeDenied", "-", null)]
    public async Task Link_Should_UseTheContractOfTheChosenStep_When_TheContractsDiffer(
        string input,
        string scope,
        string query,
        string errors,
        string diagnostics,
        string? ran)
    {
        // arrange
        var test = new CompilationTest(
            ReadSteps
                .Replace("INPUT", input, StringComparison.Ordinal)
                .Replace("SCOPE", scope, StringComparison.Ordinal));
        test.Add(OverloadObservation.Model, "Model.cs");
        test.Add(
            $$"""
            using Foam;
            using static Initiatives.SExtensions;
            using static Projects.SExtensions;
            namespace App;
            [Step] public sealed partial record Caller(Memory.Session Session, int Id)
            {
                private IStep<int> Execute() => {{query}};
            }
            """,
            "Caller.cs");

        // act
        // Without a service for its resource, the step cannot run.
        var observation = await OverloadObservation.ReadAsync(
            test,
            entry: ran is null ? null : "new App.Caller(new Memory.Session(true), 1)");
        var contract = test.Run()
            .Output.GetTypeByMetadataName("App.Caller")!
            .GetAttributes()
            .Single(static attribute => attribute.AttributeClass!.Name == nameof(StepContractAttribute));

        // assert
        Assert.Equal(observation.CSharp, observation.Foam);
        Assert.Equal(
            (diagnostics, OverloadObservation.None, ran ?? OverloadObservation.None),
            (observation.FoamDiagnostics, observation.CSharpErrors, observation.Ran));
        Assert.Equal(
            errors,
            string.Join(
                ", ",
                contract.ConstructorArguments[0].Values.Select(static item => ((ITypeSymbol)item.Value!).Name)));
        Assert.Equal(ran is null, contract.ToString()!.Contains("Memory.Tenant", StringComparison.Ordinal));
    }
}
