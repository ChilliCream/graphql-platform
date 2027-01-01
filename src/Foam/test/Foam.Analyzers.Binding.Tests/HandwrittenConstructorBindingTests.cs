using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed class HandwrittenConstructorBindingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_Should_CheckTheChild_When_TheHandwrittenConstructorBindsAfterGeneration(bool sourceReference)
    {
        // arrange
        var library = Library();
        const string call = "new Lib.Wrap(new Guarded(Id))";
        var reference = Reference(library, sourceReference);
        var uncheckedSource = Consumer(call);
        var checkedSource = Consumer($"Checks.Confirm(Id).Then(_ => {call})");

        // act
        var rejected = Compile(uncheckedSource, reference);
        var accepted = Compile(checkedSource, reference);
        var issues = await rejected.AnalyzeAsync();
        var acceptedIssues = await accepted.AnalyzeAsync();

        // assert
        Assert.Null(BoundParameter(rejected.Input));
        Assert.Equal("Foam.IStep<int>", BoundParameter(accepted.Output));
        Assert.Equal("FOAM401", Assert.Single(issues).Id);
        Assert.Empty(acceptedIssues);
        Assert.Equal(7, await ExecuteAsync(library, accepted));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_Should_KeepTheOverload_When_GenerationDoesNotChangeTheBinding(bool sourceReference)
    {
        // arrange
        var library = Library("private Wrap(object child) : this(Flow.Ok(0)) { }");
        var reference = Reference(library, sourceReference);

        // act
        var app = Compile(Consumer("new Lib.Wrap(Ok(Id))"), reference);
        var issues = await app.AnalyzeAsync();

        // assert
        const string parameter = "Foam.IStep<int>";
        Assert.Equal(parameter, BoundParameter(app.Input));
        Assert.Equal(parameter, BoundParameter(app.Output));
        Assert.Empty(issues);
        Assert.Equal(7, await ExecuteAsync(library, app));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_Should_MapTheConstructor_When_TheWrapperClosesOverAnApplicationType(bool sourceReference)
    {
        // arrange
        var library = Library(generic: true);
        var reference = Reference(library, sourceReference);
        const string leaf = """
            public sealed record Box(int Number);
            [Step] public sealed partial record ReadBox(int Number)
            {
                private Box Execute() => new(Number);
            }
            """;
        var source = Consumer("new Lib.Wrap<Box>(new ReadBox(Id)).Map(box => box.Number)") + "\n" + leaf;

        // act
        var app = Compile(source, reference);
        var issues = await app.AnalyzeAsync();

        // assert
        Assert.Equal("Foam.IStep<App.Box>", BoundParameter(app.Output));
        Assert.Empty(issues);
        Assert.Equal(7, await ExecuteAsync(library, app));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_Should_RejectConstruction_When_GenerationLeavesTwoApplicableOverloads(bool sourceReference)
    {
        // arrange
        var library = Library(
            """
            public Wrap(IStep<int> child, System.IFormattable marker) : this(child) { }
            public Wrap(IStep<int> child, System.IComparable marker) : this(child) { }
            """);
        var reference = Reference(library, sourceReference);

        // act
        var app = Compile(Consumer("new Lib.Wrap(new Guarded(Id), 1)"), reference);
        var issues = await app.AnalyzeAsync();

        // assert
        Assert.Null(BoundParameter(app.Output));
        Assert.Equal("FOAM201", Assert.Single(issues).Id);
        Assert.Contains(app.Output.GetDiagnostics(TestContext.Current.CancellationToken), d => d.Id == "CS0121");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Link_Should_RejectConstruction_When_AccessibleOverloadUsesTypedStep(
        bool sourceReference,
        bool guarded)
    {
        // arrange
        var library = Library(
            "public Wrap(IStep<int, Never> child) : this((IStep<int>)child) { }",
            objectFallback: true);
        var source = Consumer("new Lib.Wrap(new Guarded(Id))");
        if (!guarded)
        {
            source = source.Replace("[Requires<May>] ", "", StringComparison.Ordinal);
        }

        // act
        var app = Compile(source, Reference(library, sourceReference));
        var issues = await app.AnalyzeAsync();

        // assert
        Assert.Equal("object", BoundParameter(app.Input));
        Assert.Equal("Foam.IStep<int, Foam.Never>", BoundParameter(app.Output));
        Assert.Equal(
            guarded ? ["FOAM201", "FOAM205"] : ["FOAM201"],
            issues.Select(static issue => issue.Id).Order());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_Should_AcceptConstruction_When_TypedOverloadIsInaccessible(bool sourceReference)
    {
        // arrange
        var library = Library(
            "private Wrap(IStep<int, Never> child) : this((IStep<int>)child) { }",
            objectFallback: true);
        var source = Consumer("new Lib.Wrap(new Guarded(Id))")
            .Replace("[Requires<May>] ", "", StringComparison.Ordinal);

        // act
        var app = Compile(source, Reference(library, sourceReference));
        var issues = await app.AnalyzeAsync();

        // assert
        Assert.Equal("object", BoundParameter(app.Output));
        Assert.Empty(issues);
        Assert.Equal(0, await ExecuteAsync(library, app));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task Link_Should_RejectConstructionOnly_When_TheConsumerCanSeeASecondConstructor(
        bool sourceReference,
        bool friend)
    {
        // arrange
        var library = Library(
            "internal Wrap(int value) : this(Flow.Ok(value)) { }",
            assemblyAttributes: friend
                ? "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Consumer\")]"
                : "");
        var source = Consumer("new Lib.Wrap(Ok(Id))");
        var reference = Reference(library, sourceReference);

        // act
        var app = Compile(source, reference);
        var issues = await app.AnalyzeAsync();
        var result = friend ? default : await ExecuteAsync(library, app);

        // assert
        Assert.Equal("Foam.IStep<int>", BoundParameter(app.Output));
        if (friend)
        {
            var issue = Assert.Single(issues);
            Assert.Equal("FOAM201", issue.Id);
            Assert.Equal(
                "'App.Run' cannot compose 'new Lib.Wrap(Ok(Id))'. The step has another accessible constructor. "
                    + "The library must expose one accessible constructor with inputs Foam can verify. "
                    + "Do not cast the expression to 'IStep<T>' to hide its shape. "
                    + "See https://chillicream.com/docs/foam/diagnostics/foam201 or "
                    + "docs/diagnostics/foam201.md in the Foam package.",
                issue.GetMessage());
        }
        else
        {
            Assert.Empty(issues);
            Assert.Equal(7, result);
        }
    }

    [Fact]
    public async Task Link_Should_RejectConstruction_When_AHelperRebindsAConstructorArgument()
    {
        // arrange
        var library = Library("public Wrap(string data) : this(Flow.Ok(7)) { }", objectFallback: true);
        var source = Consumer("new Lib.Wrap(Pick(new Guarded(Id)))")
            .Replace("[Requires<May>] ", "", StringComparison.Ordinal)
            .Replace("private IStep<int> Execute() => new Lib.Wrap", """
                private static object Pick(object value) => 0;
                    private static string Pick(IStep<int, Never> value) => "changed";
                    private IStep<int> Execute() => new Lib.Wrap
                """, StringComparison.Ordinal);

        // act
        var app = Compile(source, Reference(library, sourceReference: false));
        var issues = await app.AnalyzeAsync();

        // assert
        Assert.Equal("object", BoundParameter(app.Input));
        Assert.Equal("string", BoundParameter(app.Output));
        Assert.Equal("FOAM201", Assert.Single(issues).Id);
    }

    [Theory]
    [InlineData("[StepFactory]", "FOAM202")]
    [InlineData("", "FOAM206")]
    [InlineData(null, null)]
    public async Task Link_Should_CompareChainedFactoryBinding_When_ATypedOverloadMayRebindTheCall(
        string? attribute,
        string? diagnostic)
    {
        // arrange
        var overload = attribute is null ? "" : attribute + "\n"
            + "public static Wrap Wrap(this IStep<int> next, IStep<int, Never> value) => new(value);";
        var library = Library(extensions: $$"""
            public static class StepExtensions
            {
                [StepFactory]
                public static Wrap Wrap(this IStep<int> next, object value) => new(next);

                {{overload}}
            }
            """);
        var source = ("using Lib;\n" + Consumer("Ok(0).Wrap(new Guarded(Id))"))
            .Replace("[Requires<May>] ", "", StringComparison.Ordinal);

        // act
        var app = Compile(source, Reference(library, sourceReference: false));
        var issues = await app.AnalyzeAsync();

        // assert
        Assert.Equal("object", BoundExtensionParameter(app.Input));
        Assert.Equal(attribute is null ? "object" : "Foam.IStep<int, Foam.Never>", BoundExtensionParameter(app.Output));
        if (diagnostic is null)
        {
            Assert.Empty(issues);
            Assert.Equal(0, await ExecuteAsync(library, app));
        }
        else
        {
            Assert.Equal(diagnostic, Assert.Single(issues).Id);
        }
    }

    [Theory]
    [InlineData("local")]
    [InlineData("pe")]
    [InlineData("compilation")]
    public async Task Link_Should_RejectASecondConstructor_When_TheWrapperIsGenerated(string referenceKind)
    {
        // arrange
        const string wrapper = """
            public sealed class WrapperMay;
            [Foam.Step] public sealed partial record Wrap([Foam.Requires<WrapperMay>] object Child)
            {
                public Wrap(Foam.IStep<int> child) : this((object)child) { }
                private int Execute() => 0;
            }
            """;
        var library = new CompilationTest("namespace Lib;\n" + wrapper, "Library").Run();
        var source =
            referenceKind == "local"
                ? Consumer("new Wrap(new Guarded(Id))") + "\n" + wrapper
                : Consumer("new Lib.Wrap(new Guarded(Id))");
        var reference = referenceKind == "local" ? null : Reference(library, referenceKind == "compilation");

        // act
        var app = new CompilationTest(source, reference: reference).Run();
        var issues = await app.AnalyzeAsync();
        var libraryIssues = await library.AnalyzeAsync();

        // assert
        Assert.Contains(libraryIssues, d => d.Id == "FOAM104");
        Assert.Contains(issues, d => d.Severity == DiagnosticSeverity.Error);
        if (referenceKind == "local")
        {
            Assert.Contains(issues, d => d.Id == "FOAM104");
        }
    }

    [Theory]
    [InlineData("int value, __arglist", "Id, __arglist()", "The constructor takes a variable argument list.")]
    [InlineData("in int value", "Id", "The constructor takes 'value' by reference.")]
    [InlineData("ref int value", "ref s_value", "The constructor takes 'value' by reference.")]
    [InlineData("params int[] values", "Id", "The constructor declares 'values' as a 'params' parameter.")]
    [InlineData(
        "IStep<int> left, IStep<int> right",
        "Ok(1), Ok(2)",
        "The constructor takes more than one 'IStep<T>' parameter.")]
    [InlineData(
        "int value, int Value",
        "Id, Id",
        "Two constructor parameter names differ only in the case of their first letter.")]
    public void Link_Should_ExplainTheRejection_When_TheConstructorHasAnUnsupportedSignature(
        string parameters,
        string arguments,
        string reason)
    {
        // arrange
        var library = new CompilationTest(
            $$"""
            using Foam;
            namespace Lib;

            [StepContract]
            public sealed class Hand : IStep<int>
            {
                public Hand({{parameters}}) { }

                IPlan<int> IStep<int>.Plan => throw new System.NotSupportedException();
            }
            """,
            "Library").Run();
        var call = $"new Lib.Hand({arguments})";
        var source = $$"""
            using Foam;
            using static Foam.Flow;
            namespace App;

            [Step] public sealed partial record Run(int Id)
            {
                private static int s_value = 7;
                private IStep<int> Execute() => {{call}};
            }
            """;
        var test = new CompilationTest(source, reference: library.EmitReference());

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", issue.Id);
        Assert.Equal(
            $"'App.Run' cannot compose '{call}'. {reason} "
                + "The library must expose one accessible constructor with inputs Foam can verify. "
                + "Do not cast the expression to 'IStep<T>' to hide its shape. See "
                + "https://chillicream.com/docs/foam/diagnostics/foam201 or "
                + "docs/diagnostics/foam201.md in the Foam package.",
            issue.GetMessage());
    }

    private static string? BoundExtensionParameter(Compilation compilation)
    {
        var tree = compilation.SyntaxTrees.Single(static item => item.FilePath == "Steps.cs");
        var call = tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Single(static item =>
                item.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Wrap" });
        return (compilation.GetSemanticModel(tree).GetSymbolInfo(call).Symbol as IMethodSymbol)
            ?.Parameters[^1].Type.ToDisplayString();
    }

    private static string? BoundParameter(Compilation compilation)
    {
        var tree = compilation.SyntaxTrees.Single(static item => item.FilePath == "Steps.cs");
        var creation = tree.GetRoot()
            .DescendantNodes()
            .OfType<ObjectCreationExpressionSyntax>()
            .Single(static item => item.Type.ToString().StartsWith("Lib.Wrap", StringComparison.Ordinal));
        return (compilation.GetSemanticModel(tree).GetSymbolInfo(creation).Symbol as IMethodSymbol)
            ?.Parameters[0]
            .Type.ToDisplayString();
    }

    private static string Consumer(string body)
        => $$"""
            using Foam;
            using static Foam.Flow;
            namespace App;

            public sealed class May;

            public static partial class Checks
            {
                [Step] public sealed partial record Confirm([Proves<May>] int Value)
                {
                    private Result<Unit> Execute() => Ok();
                }
            }

            [Step] public sealed partial record Guarded([Requires<May>] int Value)
            {
                private int Execute() => Value;
            }

            [Step] public sealed partial record Run(int Id)
            {
                private IStep<int> Execute() => {{body}};
            }

            public static class Probe
            {
                public static async System.Threading.Tasks.Task<int> ExecuteAsync()
                    => (await new StepExecutor().ExecuteAsync(new Run(7))).Value;
            }
            """;

    private static MetadataReference Reference(RunResult library, bool sourceReference)
        => sourceReference ? library.Output.ToMetadataReference() : library.EmitReference(metadataOnly: true);

    private static RunResult Compile(string source, MetadataReference reference)
        => new CompilationTest(source, reference: reference, withImplementationOutput: true).Run();

    private static async Task<int> ExecuteAsync(RunResult library, RunResult app)
    {
        app.AssertValid();
        var context = new AssemblyLoadContext(nameof(HandwrittenConstructorBindingTests), isCollectible: true);
        try
        {
            Load(library);
            var probe = Load(app).GetType("App.Probe", throwOnError: true)!;
            return await (Task<int>)probe.GetMethod("ExecuteAsync")!.Invoke(null, null)!;
        }
        finally
        {
            context.Unload();
        }

        System.Reflection.Assembly Load(RunResult run)
        {
            using var image = new MemoryStream();
            var result = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(result.Success, string.Join('\n', result.Diagnostics));
            image.Position = 0;
            return context.LoadFromStream(image);
        }
    }

    private static RunResult Library(
        string extraConstructors = "",
        bool generic = false,
        bool objectFallback = false,
        string extensions = "",
        string assemblyAttributes = "")
    {
        var type = generic ? "TValue" : "int";
        var wrapper = generic ? "Wrap<TValue>" : "Wrap";
        var constructors = objectFallback
            ? """
                public Wrap(object child) => Child = Flow.Ok(0);
                private Wrap(IStep<int> child) => Child = child;
                """
            : $"public Wrap(IStep<{type}> child) => Child = child;";
        return new CompilationTest(
            $$"""
            using Foam;
            {{assemblyAttributes}}
            namespace Lib;

            [StepContract]
            public sealed class {{wrapper}} : IStep<{{type}}>
            {
                private static readonly Plan<{{wrapper}}, {{type}}> s_plan = new(
                    PlanNode.CallAsync<{{wrapper}}, IStep<{{type}}>, {{type}}>(static (ref step, _) => step.Child,
                        contract: new() { DispatchedChildInput = 0 }));

                {{constructors}}
                {{extraConstructors}}

                public IStep<{{type}}> Child { get; }
                IPlan<{{type}}> IStep<{{type}}>.Plan => s_plan;
            }

            {{extensions}}
            """,
            "Library",
            withImplementationOutput: true).Run();
    }
}
