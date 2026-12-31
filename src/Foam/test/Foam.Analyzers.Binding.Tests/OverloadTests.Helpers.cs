namespace Foam.Analyzers.Tests;

public sealed partial class OverloadTests
{
    // Before generation C# binds the call to the helper, whose value has another type.
    private const string HelperWithTheStepName = """

        namespace App
        {
            public static class Helper
            {
                public static Foam.IStep<Model.Entity> Load(object x) => null!;
            }
            public static class Describe
            {
                public static string It(Model.Entity value) => "entity";
                public static string It(Model.Project value) => "project";
            }
            public static partial class S
            {
                [Foam.Step] public sealed partial record Note(string Text)
                {
                    private Foam.Result<string> Execute() => Foam.Flow.Ok(Model.Ran.Add(Text, Text));
                }
            }
        }
        """;

    private const string HelperInQuery = "from a in Load(Project) let c = a from b in S.Note(Describe.It(c)) select b";

    private const string HelperInWhenAll =
        "Flow.WhenAll(Load(Project), Load(Project)).Map((a, b) => Describe.It(a) + b.Id)";

    [Theory]
    [InlineData(HelperInQuery, "Load(Project)", 1)]
    [InlineData(HelperInWhenAll, "Load(Project)", 2)]
    [InlineData("Flow.Ok(Project).Then(x => Load(x)).Then(a => S.Note(Describe.It(a)))", "Load(x)", 1)]
    public void Link_Should_AskForTheNamespace_When_AHelperHasTheNameOfTheSteps(string body, string call, int count)
    {
        // arrange
        var test = CreateWithHelper(body);

        // act
        var issues = test.Run(allowAuthoredErrors: true).GeneratorDiagnostics;

        // assert
        Assert.Equal(Enumerable.Repeat("FOAM202", count), issues.Select(static issue => issue.Id));
        Assert.All(
            issues,
            issue =>
            {
                Assert.StartsWith(
                    $"'{call}' in 'App.Caller' matches the step 'N0.S.Load' and the helper method 'App.Helper.Load'. "
                        + $"Name the intended factory explicitly: 'global::N0.S.{call}'.",
                    issue.GetMessage(),
                    StringComparison.Ordinal);
                Assert.Equal("N0.S.Load", issue.Properties["foam.candidates"]);
            });
        // Each call has its own diagnostic.
        Assert.Equal(count, issues.Select(static issue => issue.Location.SourceSpan).Distinct().Count());
    }

    [Theory]
    [InlineData(HelperInQuery, "N0.S.Load, project")]
    [InlineData(HelperInWhenAll + ".Then(text => S.Note(text))", "N0.S.Load, N0.S.Load, project11")]
    public async Task Link_Should_KeepTheTypeOfTheStep_When_TheCallNamesTheNamespaceBesideAHelper(
        string body,
        string expected)
    {
        // arrange
        var test = CreateWithHelper(body.Replace("Load(", "N0.S.Load(", StringComparison.Ordinal));

        // act
        var observation = await OverloadObservation.ReadAsync(test, entry: Entry);

        // assert
        Assert.Equal(
            (expected, OverloadObservation.None, OverloadObservation.None),
            (observation.Ran, observation.FoamDiagnostics, observation.CSharpErrors));
    }

    private static CompilationTest CreateWithHelper(string body)
    {
        var test = new CompilationTest(
            OverloadObservation.Model
                + HelperWithTheStepName
                + DeclareGroupedOverload(0, "Project V -> Project", Layout.Classes)
                + DeclareGroupedOverload(1, "Initiative V -> Initiative", Layout.Classes));
        const string imports =
            "using N0;\nusing static N0.SExtensions;\nusing static N1.SExtensions;\nusing static App.Helper;\n";
        test.Add(DeclareCaller(body, "string", imports), "Caller.cs");
        return test;
    }
}
