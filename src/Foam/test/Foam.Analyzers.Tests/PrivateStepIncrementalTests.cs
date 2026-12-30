using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class PrivateStepIncrementalTests
{
    private const string Root = """
        using Foam;
        using static Foam.Flow;
        namespace Shop;
        public sealed record Missing(int Id);
        public sealed record Denied(int Id);
        [Step] public sealed partial record AddKey(int Id)
        {
            private IStep<int> Execute() => Create();
        }
        """;

    private const string Part = """
        using Foam;
        using static Foam.Flow;
        namespace Shop;
        public sealed partial record AddKey
        {
            private IStep<int> Create() => Step(() => Id < 0 ? Error(new Missing(Id)) : Ok(Id + 1));
        }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Generate_Should_UpdateTheErrorUnion_When_ThePrivateLambdaChangesItsErrors(bool separateFile)
    {
        // arrange
        var test = Create(separateFile);
        var before = test.Run();

        // act
        Replace(test, Part.Replace("new Missing", "new Denied", StringComparison.Ordinal), separateFile);
        var after = test.Run();

        // assert
        before.AssertValid();
        after.AssertValid();
        AssertError(before, "Missing");
        AssertError(after, "Denied");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Generate_Should_KeepTheOutputsCached_When_AnEditDoesNotChangeThePrivateContract(bool separateFile)
    {
        // arrange
        var test = Create(separateFile);
        var before = test.Run();

        // act
        Replace(test, Part.Replace("Id + 1", "Id + 2", StringComparison.Ordinal), separateFile);
        var after = test.Run();

        // assert
        before.AssertValid();
        after.AssertValid();
        AssertError(after, "Missing");
        var outputs = after
            .Result.TrackedOutputSteps.Values.SelectMany(steps => steps)
            .SelectMany(step => step.Outputs)
            .ToArray();
        Assert.NotEmpty(outputs);
        Assert.All(outputs, output => Assert.Equal(IncrementalStepRunReason.Cached, output.Reason));
    }

    [Theory]
    [InlineData("body", false)]
    [InlineData("body", true)]
    [InlineData("accessibility", false)]
    [InlineData("accessibility", true)]
    [InlineData("overload", false)]
    [InlineData("overload", true)]
    public async Task Generate_Should_UpdateThePlan_When_ASeparatePartChangesPrivateStepEligibility(
        string edit,
        bool startsEligible)
    {
        // arrange
        var other = edit switch
        {
            "body" => Part.Replace(
                "Step(() => Id < 0 ? Error(new Missing(Id)) : Ok(Id + 1))",
                "Ok(Id + 1)",
                StringComparison.Ordinal),
            "accessibility" => Part.Replace("private IStep", "internal IStep", StringComparison.Ordinal),
            _ => Part.Insert(Part.LastIndexOf('}'), "    private IStep<int> Create(int value) => Ok(value);\n")
        };
        var test = new CompilationTest(Root, withImplementationOutput: true);
        test.Add(startsEligible ? Part : other, "PrivateMethods.cs");
        var before = test.Run();

        // act
        test.Replace("PrivateMethods.cs", startsEligible ? other : Part);
        var after = test.Run();

        // assert
        var eligible = startsEligible ? before : after;
        var ineligible = startsEligible ? after : before;
        eligible.AssertValid();
        AssertError(eligible, "Missing");
        var issues = await ineligible.AnalyzeAsync();
        if (edit == "body")
        {
            Assert.Contains(issues, d => d.Id == "FOAM212");
        }
        else
        {
            Assert.Equal("FOAM231", Assert.Single(issues).Id);
        }
        Assert.Null(ineligible.Output.GetTypeByMetadataName("Shop.AddKey+__FoamStep_Create"));
    }

    private static void AssertError(RunResult run, string name)
    {
        var error = run.Output.GetTypeByMetadataName("Shop.AddKey+Error");
        Assert.NotNull(error);
        var factory = Assert.Single(error.GetUnionCaseFactories());
        Assert.Equal(name, factory.Parameters[0].Type.Name);
    }

    private static void Replace(CompilationTest test, string part, bool separateFile)
        => test.Replace(separateFile ? "PrivateMethods.cs" : "Steps.cs", separateFile ? part : InOneFile(part));

    private static CompilationTest Create(bool separateFile)
    {
        var test = new CompilationTest(separateFile ? Root : InOneFile(Part), withImplementationOutput: true);
        if (separateFile)
        {
            test.Add(Part, "PrivateMethods.cs");
        }
        return test;
    }

    private static string InOneFile(string part) => Root[..Root.LastIndexOf('}')] + part[(part.IndexOf('{') + 1)..];
}
