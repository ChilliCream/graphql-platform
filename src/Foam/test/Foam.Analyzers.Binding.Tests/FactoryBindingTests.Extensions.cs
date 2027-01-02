using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public partial class FactoryBindingTests
{
    private const string Wrap = """

        [Step] public partial record Wrap(IStep<int> Child)
        {
            private IStep<int> Execute() => Child.Then(id => S.Load(id));
        }
        """;

    private const string Reader = """
        using Foam;
        namespace App;
        public static partial class S
        {
            [Step] public partial record Start(int Id)
            {
                private Result<int> Execute() => Flow.Ok(Id);
            }
        }
        [Step] public partial record Read(int Id)
        {
            private IStep<int> Execute() => RECEIVER.Wrap();
        }
        """;

    [Theory]
    [InlineData("Generated", "S.Start(Id)", false, "new Missing()", "Alpha.Missing")]
    [InlineData("Bound", "Flow.Ok(Id)", false, "new Missing()", "Alpha.Missing")]
    [InlineData(
        "GeneratedNameable",
        "S.Start(Id)",
        false,
        "new System.InvalidOperationException()",
        "System.InvalidOperationException")]
    [InlineData("BoundGlobal", "Flow.Ok(Id)", true, "new Missing()", "Alpha.Missing")]
    public async Task Link_Should_FollowTheVisibleExtension_When_ANearerWrapperAppearsAndDisappears(
        string caseName,
        string receiver,
        bool global,
        string failure,
        string? importedError)
    {
        // arrange
        var producer = new CompilationTest(
            GroupSteps(Alpha.Replace("new Missing()", failure) + Wrap),
            "Producer").Run();
        var test = new CompilationTest(
            GroupSteps(Beta + Wrap),
            reference: WithRemoteAlias(producer.EmitReference(metadataOnly: true), global));
        var source = "extern alias Remote;\nusing Remote::Alpha;\n" + Reader.Replace("RECEIVER", receiver);
        var nearer = GroupSteps(Beta + Wrap).Replace("namespace Beta;", "namespace App;").Replace("Deleted", "Removed");
        test.Add(source, "Read.cs");
        var original = test.Run();

        // act
        test.Add(nearer, "Nearer.cs");
        var added = test.Run();
        var withNearer = test.Fork();
        test.Remove("Nearer.cs");
        var removed = test.Run();

        // assert
        Assert.Equal([("Producer", importedError), ("Consumer", (string?)null), ("Producer", importedError)],
            new[] { original, added, removed }.Select(GetExtensionBinding));
        await AssertExtensionDiagnosticsAsync(original, importedError is null ? ["FOAM201"] : [], []);
        await AssertExtensionDiagnosticsAsync(added, ["FOAM202"], []);
        await AssertExtensionDiagnosticsAsync(removed, importedError is null ? ["FOAM201"] : [], []);
        await AssertMatchesFreshAsync(withNearer, added);
        await AssertMatchesFreshAsync(test, removed);
        if (caseName == "Generated")
        {
            await removed.GetSnapshot(previous: added, reference: producer)
                .MatchMarkdownAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task Link_Should_UseTheVisibleExtension_When_AGlobalNamespaceImportChanges()
    {
        // arrange
        var test = new CompilationTest(GroupSteps(Beta + Wrap));
        test.Add(
            GroupSteps(Alpha + Wrap.Replace("IStep<int> Child", "IStep<int> Child, int Optional = 0")),
            "Alpha.cs");
        test.Add(Reader.Replace("RECEIVER", "S.Start(Id)"), "Read.cs");
        test.Add("global using Alpha;", "Imports.cs");
        var original = test.Run();

        // act
        test.Replace("Imports.cs", "global using Beta;");
        var retargeted = test.Run();
        var withImport = test.Fork();
        test.Remove("Alpha.cs");
        test.Remove("Imports.cs");
        var removed = test.Run();

        // assert
        Assert.Equal([("Consumer", "Alpha.Missing"), ("Consumer", "Beta.Deleted")],
            new[] { original, retargeted }.Select(GetExtensionBinding));
        await AssertExtensionDiagnosticsAsync(original, [], []);
        await AssertExtensionDiagnosticsAsync(retargeted, [], []);
        Assert.Null(removed.Output.GetTypeByMetadataName("App.Read+Error"));
        Assert.Equal(["FOAM201"], removed.GeneratorDiagnostics.Select(static issue => issue.Id));
        Assert.Empty(await GetUsageDiagnosticsAsync(removed));
        Assert.Equal(["CS1061"], removed.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static issue => issue.Severity >= DiagnosticSeverity.Warning).Select(static issue => issue.Id));
        await AssertMatchesFreshAsync(withImport, retargeted);
        await AssertMatchesFreshAsync(test, removed);
        await retargeted.GetSnapshot(previous: original).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("FirstInput", "int Id, IStep<int> Child", "Child.Then(_ => S.Load(Id))")]
    public async Task Link_Should_KeepTheImportedExtension_When_TheNearerWrapperCannotApply(
        string caseName,
        string inputs,
        string body)
    {
        // arrange
        var producer = new CompilationTest(GroupSteps(Alpha + Wrap), "Producer").Run();
        var local = GroupSteps(Beta + Wrap)
            .Replace("namespace Beta;", "namespace App;")
            .Replace("IStep<int> Child", inputs)
            .Replace("Child.Then(id => S.Load(id))", body);
        var test = new CompilationTest(local,
            reference: WithRemoteAlias(producer.EmitReference(metadataOnly: true), global: true));
        test.Add("extern alias Remote;\nusing Remote::Alpha;\n" + Reader.Replace("RECEIVER", "S.Start(Id)"), "Read.cs");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(("Producer", "Alpha.Missing"), GetExtensionBinding(run));
        await AssertExtensionDiagnosticsAsync(run, [], []);
        await run.GetSnapshot(caseName, reference: producer).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Link_Should_ReportAnOpaqueCall_When_ExtensionsCompeteInOneUsingGroup()
    {
        // arrange
        var producer = new CompilationTest(GroupSteps(Alpha + Wrap), "Producer").Run();
        var test = new CompilationTest(
            GroupSteps(Beta + Wrap),
            reference: WithRemoteAlias(producer.EmitReference(metadataOnly: true), global: true));
        test.Add(
            "extern alias Remote;\nusing Remote::Alpha;\nusing Beta;\n" + Reader.Replace("RECEIVER", "S.Start(Id)"),
            "Read.cs");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(["CS0121"], run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning)
            .Select(static diagnostic => diagnostic.Id));
        Assert.Equal(["FOAM202"], run.GeneratorDiagnostics.Select(static diagnostic => diagnostic.Id));
        Assert.Empty(await GetUsageDiagnosticsAsync(run));
        Assert.Null(run.Output.GetTypeByMetadataName("App.Read+Error"));
        await AssertMatchesFreshAsync(test, run);
        await run.GetSnapshot(reference: producer).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Instance", "public IStep<int> Wrap() => Flow.Ok(Id);", "")]
    [InlineData("Concrete", "", "S.Start")]
    [InlineData("Typed", "", "IStep<int, Never>")]
    public async Task Link_Should_ReportAnOpaqueCall_When_AnAuthoredMethodWins(
        string caseName,
        string instance,
        string authoredReceiver)
    {
        // arrange
        var producer = new CompilationTest(GroupSteps(Alpha + Wrap), "Producer").Run();
        var test = new CompilationTest(
            GroupSteps(Beta + Wrap),
            reference: WithRemoteAlias(producer.EmitReference(metadataOnly: true), global: true));
        var source = Reader.Replace("RECEIVER", "S.Start(Id)");
        if (instance.Length > 0)
        {
            source = source.Replace("private Result<int> Execute()", instance + "\n    private Result<int> Execute()");
        }
        else
        {
            source += "\npublic static class Helpers { public static IStep<int> Wrap(this " + authoredReceiver
                + " value) => Flow.Ok(0); }";
        }
        test.Add("extern alias Remote;\nusing Remote::Alpha;\n" + source, "Read.cs");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(("Consumer", "Alpha.Missing"), GetExtensionBinding(run));
        await AssertExtensionDiagnosticsAsync(run, [], ["FOAM206"]);
        await run.GetSnapshot(caseName, reference: producer, diagnostics: await run.AnalyzeAsync())
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    private static (string Assembly, string? Error) GetExtensionBinding(RunResult run)
    {
        var (assembly, _, error) = GetExtensionIdentity(run, "Wrap");
        return (assembly, error);
    }

    private static (string Assembly, string DeclaringType, string? Error) GetExtensionIdentity(RunResult run, string name)
        => GetExtensionIdentity(run, name, "App.Read");

    private static (string Assembly, string DeclaringType, string? Error) GetExtensionIdentity(
        RunResult run,
        string name,
        string recordName)
    {
        var method = GetBoundMethod(run, name);
        var definition = method.ReducedFrom ?? method;
        var errors = run
            .Output.GetTypeByMetadataName(recordName + "+Error")
            ?.GetUnionCaseFactories()
            .SelectMany(static constructor => constructor.Parameters)
            .Select(static parameter => parameter.Type.ToDisplayString());
        return (definition.ContainingAssembly.Name, definition.ContainingType.ToDisplayString(),
            errors is null ? null : string.Join(", ", errors));
    }

    private static async Task AssertExtensionDiagnosticsAsync(RunResult run, string[] generator, string[] usage)
    {
        Assert.Equal(generator, run.GeneratorDiagnostics.Select(static diagnostic => diagnostic.Id));
        Assert.Equal(usage, (await GetUsageDiagnosticsAsync(run)).Select(static diagnostic => diagnostic.Id));
        Assert.Empty(run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
    }
}
