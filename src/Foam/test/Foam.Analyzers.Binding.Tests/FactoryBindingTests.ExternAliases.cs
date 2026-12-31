using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public partial class FactoryBindingTests
{
    [Theory]
    [InlineData("Error", "int Id", "Flow.Error(new Missing())", false)]
    [InlineData("ShadowedError", "int Id", "Flow.Error(new Missing())", true)]
    [InlineData("Requirement", "[Requires<Missing>] int Id", "Flow.Ok(Id)", true)]
    public async Task Link_Should_UseTheAliasedContract_When_AnImportedConstructorRequiresIt(
        string caseName,
        string parameters,
        string outcome,
        bool hasLocalContractType)
    {
        // arrange
        var producer = new CompilationTest(
            Alpha
                .Replace("int Id", parameters, StringComparison.Ordinal)
                .Replace("Flow.Error(new Missing())", outcome, StringComparison.Ordinal),
            "Producer").Run();
        var reference = WithRemoteAlias(producer.EmitReference(metadataOnly: true), global: false);
        var test = new CompilationTest(Alpha.Replace("Missing", "Deleted", StringComparison.Ordinal),
            reference: reference);
        if (hasLocalContractType)
        {
            test.Add("namespace Alpha; public record Missing;", "Missing.cs");
        }
        test.Add(CreateExternAliasReader("Read", "", "new Remote::Alpha.Load(Id)"), "Read.cs");

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();
        var (_, constructor) = GetBoundConstructor(run);

        // assert
        Assert.Equal(("Producer", "Alpha.Load"),
            (constructor.ContainingAssembly.Name, constructor.ContainingType.ToDisplayString()));
        Assert.Equal(caseName == "Requirement" ? ["FOAM403"] : Array.Empty<string>(),
            diagnostics.Select(static issue => issue.Id));
        Assert.Empty(run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(d => d.Severity >= DiagnosticSeverity.Warning));
        if (caseName != "Requirement")
        {
            var result = await RunImportedConstructorAsync(producer, run);
            Assert.Equal(
                ("Alpha.Missing", "Producer"),
                (result.Error.Type.FullName, result.Error.Type.Assembly.GetName().Name));
            await AssertErrorAsync(run, "Alpha.Missing");
        }
        AssertPlanSource(run, "App.Read", isLifted: true);
        await AssertMatchesFreshAsync(test, run);
        await run.GetSnapshot(caseName, reference: producer, diagnostics: diagnostics)
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("GlobalError", "new Missing()", true, "Alpha.Missing", "Producer")]
    [InlineData("SharedError", "new System.InvalidOperationException()", false,
        "System.InvalidOperationException", "System.Private.CoreLib")]
    public async Task Link_Should_UseTheImportedConstructor_When_ItsErrorCanBeNamed(
        string caseName,
        string errorExpression,
        bool global,
        string errorType,
        string errorAssembly)
    {
        // arrange
        var producer = new CompilationTest(Alpha.Replace("new Missing()", errorExpression, StringComparison.Ordinal),
            "Producer").Run();
        var reference = producer.EmitReference(metadataOnly: true);
        var remoteOnly = WithRemoteAlias(reference, global: false);
        var local = global ? "namespace Alpha; public record Load(int Id);"
            : Alpha.Replace("Missing", "Deleted", StringComparison.Ordinal);
        var test = new CompilationTest(local, reference: remoteOnly);
        test.Add(CreateExternAliasReader("Read", "", "new Remote::Alpha.Load(Id)"), "Read.cs");
        var original = test.Run();
        var originalTest = test.Fork();

        // act
        if (global)
        {
            test.ReplaceReference(remoteOnly, WithRemoteAlias(reference, global: true));
        }
        var run = test.Run();
        var (_, constructor) = GetBoundConstructor(run);
        var result = await RunImportedConstructorAsync(producer, run);

        // assert
        Assert.Equal(("Producer", "Alpha.Load"),
            (constructor.ContainingAssembly.Name, constructor.ContainingType.ToDisplayString()));
        await AssertErrorAsync(run, errorType);
        Assert.Equal(
            (errorType, errorAssembly),
            (result.Error.Type.FullName, result.Error.Type.Assembly.GetName().Name));
        AssertPlanSource(run, "App.Read", isLifted: true);
        if (global)
        {
            await AssertErrorAsync(original, "Alpha.Missing");
            await AssertMatchesFreshAsync(originalTest, original);
        }
        await AssertMatchesFreshAsync(test, run);
        await run.GetSnapshot(caseName, previous: original, reference: producer)
            .Add(global ? "Remote → Remote, global" : "Remote", "Metadata reference aliases")
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Link_Should_UseTheImportedError_When_FactoryCallsUseAnExternAlias()
    {
        // arrange
        var producer = new CompilationTest(
            Alpha + "\n" + GroupStepDeclarations(Alpha[Alpha.IndexOf("[Step]", StringComparison.Ordinal)..]),
            "Producer").Run();
        var test = new CompilationTest(
            Alpha.Replace("Missing", "Deleted") + "\npublic record Missing;",
            reference: WithRemoteAlias(producer.EmitReference(metadataOnly: true), global: false));
        (string Name, string Imports, string Call)[] readers =
        [
            ("Direct", "using Remote::Alpha;", "Remote::Alpha.S.Load(Id)"),
            ("FactoryAlias", "using Factory = Remote::Alpha.SExtensions;", "Factory.Load(Id)"),
            ("NamespaceAlias", "using Remote::Alpha; using Library = Remote::Alpha;", "Library.S.Load(Id)"),
            ("Static", "using static Remote::Alpha.SExtensions;", "Load(Id)"),
            ("Chained", "global using RemoteFactory = Remote::Alpha.SExtensions;", "Load(Id)"),
            ("MethodGroup", "using Remote::Alpha;", "Flow.Ok(Id).Then(id => Remote::Alpha.S.Load(id))")
        ];
        foreach (var (name, imports, call) in readers)
        {
            test.Add(CreateExternAliasReader(name, imports, call,
                innerImports: name == "Chained" ? "using static RemoteFactory;" : ""), name + ".cs");
        }

        // act
        var run = test.Run();

        // assert
        var diagnostics = await run.AnalyzeAsync();
        Assert.Equal([("Chained.cs", "FOAM210"), ("FactoryAlias.cs", "FOAM210")],
            diagnostics.Select(d => (d.Location.GetLineSpan().Path, d.Id)).Order());
        Assert.Empty(run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(d => d.Severity >= DiagnosticSeverity.Warning));
        foreach (var (name, _, _) in readers)
        {
            Assert.Equal("Producer", GetBoundMethod(run, "Load", name + ".cs").ContainingAssembly.Name);
            if (name is not ("Chained" or "FactoryAlias"))
            {
                Assert.NotNull(run.Output.GetTypeByMetadataName("App." + name + "+Error"));
                AssertPlanSource(run, "App." + name, isLifted: true);
            }
        }
        await AssertMatchesFreshAsync(test, run);
        await run.GetSnapshot(reference: producer, diagnostics: diagnostics)
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Link_Should_UseTheVisibleFactory_When_ACloserStaticImportAppearsAndDisappears()
    {
        // arrange
        var producer = new CompilationTest(
            GroupSteps(Alpha.Replace("new Missing()", "new System.InvalidOperationException()")),
            "Producer").Run();
        var test = new CompilationTest(Alpha.Replace("Missing", "Deleted"),
            reference: WithRemoteAlias(producer.EmitReference(metadataOnly: true), global: false));
        var withoutCloserFactory = GroupSteps(Beta.Replace("record Load(int Id)", "record Keep(int Id)"));
        test.Add(withoutCloserFactory, "Beta.cs");
        test.Add(
            CreateExternAliasReader(
                "Read",
                "global using static Remote::Alpha.SExtensions;",
                "Load(Id)",
                innerImports: "using static Beta.SExtensions;"),
            "Read.cs");
        var original = test.Run();

        // act
        test.Replace("Beta.cs", GroupSteps(Beta));
        var added = test.Run();
        var withCloserFactory = test.Fork();
        test.Replace("Beta.cs", withoutCloserFactory);
        var removed = test.Run();

        // assert
        Assert.Equal(["Producer", "Consumer", "Producer"],
            new[] { original, added, removed }.Select(r => GetBoundMethod(r, "Load").ContainingAssembly.Name));
        await AssertErrorAsync(original, "System.InvalidOperationException");
        await AssertErrorAsync(added, "Beta.Deleted");
        await AssertErrorAsync(removed, "System.InvalidOperationException");
        AssertPlanSource(removed, "App.Read", isLifted: true);
        await AssertMatchesFreshAsync(withCloserFactory, added);
        await AssertMatchesFreshAsync(test, removed);
        await removed.GetSnapshot(previous: added, reference: producer)
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Link_Should_ChangeTheExtensionContract_When_ItsGenericErrorBecomesGloballyVisible()
    {
        // arrange
        var producer = new CompilationTest(
            GroupSteps(
                Alpha.Replace("new Missing()", "new System.Collections.Generic.List<Missing>()")
                    + """

                    [Step] public partial record Wrap(IStep<int> Child)
                    {
                        private IStep<int> Execute() => Child.Then(id => S.Load(id));
                    }
                    """),
            "Producer").Run();
        var reference = producer.EmitReference(metadataOnly: true);
        var remoteOnly = WithRemoteAlias(reference, global: false);
        var test = new CompilationTest("""
            using Foam;
            namespace Beta;
            [Step] public partial record Wrap(IStep<int> Child)
            {
                private IStep<int> Execute() => Child;
            }
            """, reference: remoteOnly);
        test.Add(CreateExternAliasReader("Read", "using Remote::Alpha;", "Flow.Ok(Id).Wrap()"), "Read.cs");
        var original = test.Run();

        // act
        test.ReplaceReference(remoteOnly, WithRemoteAlias(reference, global: true));
        var edited = test.Run();

        // assert
        Assert.Equal(["Producer", "Producer"], new[] { original, edited }
            .Select(r => GetBoundMethod(r, "Wrap").ReducedFrom!.ContainingAssembly.Name));
        await AssertErrorAsync(original, "System.Collections.Generic.List<Alpha.Missing>");
        await AssertErrorAsync(edited, "System.Collections.Generic.List<Alpha.Missing>");
        AssertPlanSource(edited, "App.Read", isLifted: true);
        await AssertMatchesFreshAsync(test, edited);
        await edited.GetSnapshot(previous: original, reference: producer)
            .Add("Remote → Remote, global", "Metadata reference aliases")
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Link_Should_ReportAnOpaqueCall_When_AGlobalNameSelectsADifferentErrorType()
    {
        // arrange
        var producer = new CompilationTest(GroupSteps(Alpha), "Producer").Run();
        var test = new CompilationTest("namespace Alpha; public record Missing;",
            reference: WithRemoteAlias(producer.EmitReference(metadataOnly: true), global: true));
        test.Add(CreateExternAliasReader("Read", "using Remote::Alpha;", "Remote::Alpha.S.Load(Id)"), "Read.cs");

        // act
        var run = test.Run();

        // assert
        Assert.Equal("Producer", GetBoundMethod(run, "Load").ContainingAssembly.Name);
        await AssertOpaqueAsync(run, "App.Read");
        AssertPlanSource(run, "App.Read", isLifted: false);
        await AssertMatchesFreshAsync(test, run);
        await run.GetSnapshot(reference: producer).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    private static MetadataReference WithRemoteAlias(MetadataReference reference, bool global)
        => reference.WithAliases(global ? ["Remote", "global"] : ["Remote"]);

    private static (ObjectCreationExpressionSyntax Creation, IMethodSymbol Constructor) GetBoundConstructor(RunResult run)
    {
        var tree = run.Output.SyntaxTrees.Single(tree => tree.FilePath == "Read.cs");
        var cancellationToken = TestContext.Current.CancellationToken;
        var creation = tree.GetRoot(cancellationToken).DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Single();
        var constructor = (IMethodSymbol)run.Output.GetSemanticModel(tree).GetSymbolInfo(creation, cancellationToken).Symbol!;
        return (creation, constructor);
    }

    private static async Task<Result<int>> RunImportedConstructorAsync(RunResult producer, RunResult consumer)
    {
        var context = new AssemblyLoadContext(nameof(FactoryBindingTests), isCollectible: true);
        try
        {
            LoadAssembly(producer.Output);
            var type = LoadAssembly(consumer.Output).GetType("App.Read", throwOnError: true)!;
            var step = (IStep<int>)Activator.CreateInstance(type, 42)!;
            return await TestExecutor.ExecuteAsync(step);
        }
        finally
        {
            context.Unload();
        }

        Assembly LoadAssembly(Compilation compilation)
        {
            using var stream = new MemoryStream();
            var emit = compilation.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Empty(emit.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning));
            stream.Position = 0;
            return context.LoadFromStream(stream);
        }
    }

    private static string CreateExternAliasReader(string name, string imports, string call, string innerImports = "")
    {
        var indentedImports = innerImports.Length == 0 ? "" : "    " + innerImports;
        return $$"""
            extern alias Remote;
            {{imports}}
            using Foam;
            namespace App
            {
            {{indentedImports}}
                [Step] public partial record {{name}}(int Id)
                {
                    private IStep<int> Execute() => {{call}};
                }
            }
            """;
    }

    private static void AssertPlanSource(RunResult run, string owner, bool isLifted)
    {
        var source = isLifted ? "PlanNodes" : "RejectedPlan";
        var generated = run.Output.SyntaxTrees.Where(t => t.FilePath.EndsWith("." + owner + ".g.cs", StringComparison.Ordinal)
            || t.FilePath.EndsWith($"Foam.{source}.{owner}.0.g.cs", StringComparison.Ordinal));
        var members = generated.SelectMany(tree => tree.GetRoot(TestContext.Current.CancellationToken).DescendantNodes());
        var entry = members.OfType<MethodDeclarationSyntax>().Single(m => m.Identifier.ValueText == "RunAsync"
            && m.Parent is RecordDeclarationSyntax);
        var plan = members.OfType<PropertyDeclarationSyntax>().Single(p => p.Identifier.ValueText == "Plan"
            && p.Modifiers.Any(SyntaxKind.PublicKeyword));
        var hints = run.Result.GeneratedSources.Select(static source => source.HintName).ToArray();

        // A lifted composition runs its compiled method, any other its plan.
        Assert.Equal(
            isLifted ? null : "context.Runtime.RunAsync(Plan, this, context)",
            entry.ExpressionBody?.Expression.ToString());
        Assert.Equal("__FoamPlanHolder.Plan", plan.ExpressionBody!.Expression.ToString());
        Assert.Equal(isLifted, hints.Contains($"Foam.PlanNodes.{owner}.0.g.cs"));
        Assert.Equal(!isLifted, hints.Contains($"Foam.RejectedPlan.{owner}.0.g.cs"));
    }
}
