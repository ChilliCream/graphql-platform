using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed class HandwrittenContractTests
{
    private const string Handwritten = """
        using Foam;
        using System.Threading.Tasks;

        namespace Library;

        public sealed record Missing;

        [StepContract(typeof(Missing))]
        public sealed record HandC(int Value) : IStep<int>
        {
            private static readonly Plan<HandC, int> s_plan = new(
                PlanNode.LeafAsync<HandC, int>(
                    static (ref step, context) => step.Execute(context),
                    CallContract.Empty,
                    []));

            IPlan<int> IStep<int>.Plan => s_plan;

            private ValueTask<Result<int>> Execute(StepContext context) => new(Flow.Ok(Value));
        }

        public static class Steps
        {
            [StepFactory]
            public static HandC HandC(int value) => new(value);
        }
        """;

    [Fact]
    public async Task Inspect_Should_ComposeAnOpaqueCall_When_AHandwrittenStepInTheSameProjectHasAContract()
    {
        // arrange
        const string owner = """
            using Foam;
            using Library;

            [Step]
            public sealed partial record Owner(int M)
            {
                private IStep<int> Execute() => new HandC(M);
            }
            """;
        var test = CreateLocalTest(owner);
        var withoutContract = new CompilationTest(owner);
        withoutContract.Add(Handwritten.Replace("[StepContract(typeof(Missing))]", "", StringComparison.Ordinal), "HandC.cs");

        // act
        var result = test.Run();
        var baseline = withoutContract.Run();
        var diagnostics = await result.AnalyzeAsync();

        // assert
        Assert.Equal("FOAM224", Assert.Single(diagnostics).Id);
        baseline.AssertValid();
        Assert.Equal(baseline.Result.GeneratedSources.Select(source => source.HintName),
            result.Result.GeneratedSources.Select(source => source.HintName));
        Assert.Equal(baseline.Result.GeneratedSources.Select(source => source.SourceText.ToString()),
            result.Result.GeneratedSources.Select(source => source.SourceText.ToString()));
        Assert.Contains(result.Result.GeneratedSources, source =>
            source.SourceText.ToString().Contains("PlanNode.CallAsync<", StringComparison.Ordinal));
        using var stream = new MemoryStream();
        var emit = result.Output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(emit.Diagnostics.Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        Assert.True(emit.Success);
        var assembly = Assembly.Load(stream.ToArray());
        var step =
            Assert.IsType<IStep<int>>(
                Activator.CreateInstance(assembly.GetType("Owner", throwOnError: true)!, 17),
                exactMatch: false);
        Assert.Equal(
            17,
            (await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken)).Value);
    }

    [Fact]
    public async Task Inspect_Should_WarnAtTheCreation_When_TheContractIsNotUsed()
    {
        // arrange
        var test = CreateLocalTest("""
            using Foam;
            using Library;

            [Step]
            public sealed partial record Owner(int M)
            {
                private IStep<int> Execute() => new HandC(M).Then(value => new HandC(value + 1));
            }
            """);
        const string message = "'HandC' is composed in 'Owner' without its step contract. "
            + "Foam reads a '[StepContract]' only from another assembly, so 'HandC' can fail with unknown errors here. "
            + "Remove the attribute, or move 'HandC' to another project. "
            + "See https://chillicream.com/docs/foam/diagnostics/foam224 or docs/diagnostics/foam224.md in the Foam package.";
        var tree = test.Compilation.SyntaxTrees.Single(tree => tree.FilePath == "Steps.cs");
        var spans = tree.GetRoot(TestContext.Current.CancellationToken).DescendantNodes()
            .OfType<ObjectCreationExpressionSyntax>().Select(creation => creation.Span).ToArray();

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal(2, spans.Length);
        Assert.Equal(spans, diagnostics.Select(diagnostic => diagnostic.Location.SourceSpan));
        Assert.All(diagnostics, diagnostic =>
        {
            Assert.Equal("FOAM224", diagnostic.Id);
            Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
            Assert.Equal(message, diagnostic.GetMessage());
            Assert.Equal(tree.FilePath, diagnostic.Location.GetLineSpan().Path);
        });
    }

    [Fact]
    public async Task Inspect_Should_NotWarn_When_TheContractTypeIsOnlyDeclared()
    {
        // Guard: merely declaring or constructing the type outside a composition already builds cleanly.
        // arrange
        var test = CreateLocalTest("""
            public static class Caller
            {
                public static Library.HandC Make(int value) => new Library.HandC(value);
            }
            """);

        // act
        var result = test.Run();

        // assert
        result.AssertValid();
        Assert.Empty(await result.AnalyzeAsync());
    }

    [Fact]
    public async Task Inspect_Should_ReadTheContract_When_TheStepComesFromAnotherAssembly()
    {
        // Guard: a referenced handwritten step has a recognized factory and a known error contract.
        // arrange
        var library = new CompilationTest(Handwritten, "Library").Run();
        library.AssertValid();
        var test = new CompilationTest("""
            using Foam;

            [Step]
            public sealed partial record Owner(int M)
            {
                private IStep<int> Execute() => Library.Steps.HandC(M);
            }
            """, reference: library.EmitReference(metadataOnly: true));

        // act
        var result = test.Run();

        // assert
        result.AssertValid();
        Assert.Empty(await result.AnalyzeAsync());
        var owner = result.Output.GetTypeByMetadataName("Owner")!;
        var contract = Assert.Single(owner.GetAttributes(), attribute => attribute.AttributeClass?.Name == nameof(StepContractAttribute));
        var error = Assert.Single(contract.ConstructorArguments[0].Values);
        Assert.Equal("Library.Missing", Assert.IsType<ITypeSymbol>(error.Value, exactMatch: false).ToDisplayString());
    }

    [Fact]
    public async Task Inspect_Should_KeepTheExistingRejection_When_AHandwrittenConstructorIsImported()
    {
        // Guard: an imported handwritten constructor is not a recognized factory.
        // arrange
        var library = new CompilationTest(Handwritten, "Library").Run();
        library.AssertValid();
        var test = new CompilationTest("""
            using Foam;

            [Step]
            public sealed partial record Owner(int M)
            {
                private IStep<int> Execute() => new Library.HandC(M);
            }
            """, reference: library.EmitReference(metadataOnly: true));
        var tree = test.Compilation.SyntaxTrees.Single();
        var creation = tree.GetRoot(TestContext.Current.CancellationToken).DescendantNodes()
            .OfType<ObjectCreationExpressionSyntax>().Single();

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("FOAM201", diagnostic.Id);
        Assert.Equal(creation.Span, diagnostic.Location.SourceSpan);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Inspect_Should_NotWarn_When_TheWarningIsDisabled(bool useEditorConfig)
    {
        // arrange
        const string source = """
            using Foam;
            using Library;

            [Step]
            public sealed partial record Owner(int M)
            {
                private IStep<int> Execute() => new HandC(M);
            }
            """;
        const string unguarded = """
            [Step]
            public sealed partial record OtherOwner
            {
                private IStep<int> Execute() => new HandC(42);
            }
            """;
        const string execute = "    private IStep<int> Execute() => new HandC(M);";
        var test = CreateLocalTest(useEditorConfig ? source : source + "\n" + unguarded);
        if (useEditorConfig)
        {
            test.Add("using Foam;\nusing Library;\n" + unguarded, "OtherOwner.cs");
        }

        var control = test.Run();
        if (useEditorConfig)
        {
            // Roslyn exposes per-file dotnet_diagnostic.FOAM224.severity = none through this provider.
            test.SetOptions(test.Compilation.Options.WithSyntaxTreeOptionsProvider(new FileWarningOptions()));
        }
        else
        {
            var guarded = source.Replace(execute,
                "#pragma warning disable FOAM224\n" + execute + "\n#pragma warning restore FOAM224",
                StringComparison.Ordinal);
            test.Replace("Steps.cs", guarded + "\n" + unguarded);
        }

        // act
        var result = test.Run();

        // assert
        var before = await control.AnalyzeAsync();
        Assert.Equal(2, before.Length);
        // The generator driver returns pragma-suppressed diagnostics with IsSuppressed set.
        var diagnostics = await result.AnalyzeAsync();
        var after = Assert.Single(diagnostics, diagnostic => !diagnostic.IsSuppressed);
        Assert.Equal("FOAM224", after.Id);
        var path = useEditorConfig ? "OtherOwner.cs" : "Steps.cs";
        var tree = result.Input.SyntaxTrees.Single(tree => tree.FilePath == path);
        var cancellationToken = TestContext.Current.CancellationToken;
        var creation = tree.GetRoot(cancellationToken).DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Last();
        Assert.Equal("new HandC(42)", creation.ToString());
        Assert.Equal(creation.Span, after.Location.SourceSpan);
        Assert.Same(tree, after.Location.SourceTree);
        Assert.All(before, diagnostic =>
        {
            Assert.Equal("FOAM224", diagnostic.Id);
            var authored = Assert.IsType<SyntaxTree>(diagnostic.Location.SourceTree, exactMatch: false);
            Assert.IsType<ObjectCreationExpressionSyntax>(authored.GetRoot(cancellationToken).FindNode(diagnostic.Location.SourceSpan));
        });
        Assert.Empty(result.Output.GetDiagnostics(cancellationToken).Where(issue => issue.Severity >= DiagnosticSeverity.Warning));
        Assert.Contains(result.Result.GeneratedSources, source =>
            source.SourceText.ToString().Contains("PlanNode.CallAsync<", StringComparison.Ordinal));
    }

    private sealed class FileWarningOptions : SyntaxTreeOptionsProvider
    {
        public override GeneratedKind IsGenerated(SyntaxTree tree, CancellationToken cancellationToken)
            => GeneratedKind.Unknown;

        public override bool TryGetDiagnosticValue(SyntaxTree tree, string diagnosticId, CancellationToken cancellationToken,
            out ReportDiagnostic severity)
        {
            severity = ReportDiagnostic.Suppress;
            return tree.FilePath == "Steps.cs" && diagnosticId == "FOAM224";
        }

        public override bool TryGetGlobalDiagnosticValue(string diagnosticId, CancellationToken cancellationToken,
            out ReportDiagnostic severity)
        {
            severity = ReportDiagnostic.Default;
            return false;
        }
    }

    private static CompilationTest CreateLocalTest(string source)
    {
        var test = new CompilationTest(source);
        test.Add(Handwritten, "HandC.cs");
        return test;
    }
}
