using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class InputContractTests
{
    private const string Library = """
        using Foam;
        using static Foam.Flow;
        namespace Contracts;

        public record Writable;
        public record Denied;

        public static partial class S
        {
            [Step]
            public sealed partial record Check([Ensures<Writable>] int Item)
            {
                private static bool IsWritable([Proves<Writable>] int item) => item > 0;

                private IStep<Unit> Execute() => IsWritable(Item) ? Ok() : Error(new Denied());
            }

            [Step]
            public partial record Save([Requires<Writable>] int Item)
            {
                private Result<Unit> Execute() => Ok();
            }
        }

        """;

    private const string Consumer = """
        using Foam;
        using Verify = Contracts.Verify;
        using static Foam.Flow;
        using static Contracts.SExtensions;
        namespace Application;

        [Step]
        public partial record Run(int Item)
        {
            private IStep<Unit> Execute() => Ok(Item).Then(item => CALL.Then(_ => Save(item)));
        }
        """;

    [Theory]
    [InlineData("public IStep<TValue> Next { get; } = Next;")]
    [InlineData("public IStep<TValue> Next { get; } = Next ?? throw new System.ArgumentNullException(nameof(Next));")]
    [InlineData("public readonly IStep<TValue> Next = Next;")]
    [InlineData("public IStep<TValue> Next => Foam.Flow.Ok(default(TValue)!);")]
    public void Generate_Should_RejectTheDeclaration_When_APositionalMemberIsRedeclared(string member)
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;

            [Step]
            public sealed partial record Observe<TValue>(IStep<TValue> Next)
            {
                private IStep<TValue> Execute() => Next;
            }
            """);
        test.Add($$"""
            using Foam;

            public sealed partial record Observe<TValue>
            {
                {{member}}
            }
            """, "Storage.cs");

        // act
        var run = test.Run();

        // assert
        AssertDeclarationError(run, "Observe", "FOAM104", "'Next' bypasses the input list");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Generate_Should_RejectTheDeclaration_When_AnInputIsInherited(bool useReference)
    {
        // arrange
        const string parent = "namespace Contracts; public record Base(int Item);";
        const string step = """
            using Contracts;
            using Foam;

            [Step]
            public sealed partial record Read(int Item) : Base(Item)
            {
                private Result<int> Execute() => Flow.Ok(Item);
            }
            """;
        var test = new CompilationTest(step, reference: useReference
            ? new CompilationTest(parent, "Contracts").Run().EmitReference(metadataOnly: true) : null);
        if (!useReference)
        {
            test.Add(parent, "Contracts.cs");
        }

        // act
        var run = test.Run();

        // assert
        AssertDeclarationError(run, "Read", "FOAM104", "'Item' bypasses the input list");
    }

    [Fact]
    public void Generate_Should_RejectTheDeclaration_When_ARecordStructIsMutable()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;

            [Step]
            public partial record struct Read(int Item)
            {
                private Result<int> Execute() => Flow.Ok(Item);
            }
            """);

        // act
        var run = test.Run();

        // assert
        AssertDeclarationError(run, "Read", "FOAM101", "readonly");
    }

    [Fact]
    public void Generate_Should_KeepTheInputRule_When_CSharpAllowsAnInParameter()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;

            [Step]
            public readonly partial record struct Read(in int Item)
            {
                private Result<int> Execute() => Flow.Ok(Item);
            }
            """);

        // act
        var run = test.Run();

        // assert
        Assert.DoesNotContain(run.Input.GetDiagnostics(TestContext.Current.CancellationToken), d => d.Severity == DiagnosticSeverity.Error);
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM105", issue.Id);
        Assert.Contains("passed by value", issue.GetMessage());
    }

    [Theory]
    [InlineData("new Verify()", false)]
    [InlineData("new Verify()", true)]
    [InlineData("new Verify(1) { Item = 2 }", false)]
    public void Generate_Should_RejectTheCall_When_ConstructionBypassesThePositionalInput(string call, bool useReference)
    {
        // arrange
        const string library = """
            using Foam;

            [Step]
            public readonly partial record struct Verify(int Item = 1)
            {
                private Result<int> Execute() => Flow.Ok(Item);
            }
            """;
        var producer = new CompilationTest(library, "Library").Run();
        var test = new CompilationTest($$"""
            using Foam;

            [Step]
            public sealed partial record Run
            {
                private IStep<int> Execute() => {{call}};
            }
            """, reference: useReference ? producer.EmitReference(metadataOnly: true) : null);
        if (!useReference)
        {
            test.Add(library, "Library.cs");
        }

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics, d => d.Id == (call.Contains('{') ? "FOAM215" : "FOAM216"));
        Assert.Equal(call, ReadSite(run, issue));
    }

    [Fact]
    public async Task Link_Should_KeepProof_When_TheInputsUseSynthesizedStorage()
    {
        // arrange
        const string library = """
            using Foam;
            using static Foam.Flow;
            namespace Contracts;

            public record Writable;
            public record Base;

            public static partial class S
            {
                [Step]
                public sealed partial record Check([Proves<Writable>] int Item) : Base
                {
                    private Result<Unit> Execute() => Ok();
                }

                [Step]
                public sealed partial record Save([Requires<Writable>] int Item)
                {
                    private Result<Unit> Execute() => Ok();
                }

                [Step]
                public sealed partial record Verify<TValue>(IStep<TValue> Next, int Item, int Limit = 1)
                {
                    private IStep<TValue> Execute() => S.Check(Item).Then(_ => Next);
                }
            }
            """;
        const string consumer = """
            using Contracts;
            using Foam;
            using static Foam.Flow;
            namespace Application;

            [Step]
            public sealed partial record Run(int Item)
            {
                private IStep<Unit> Execute() => new S.Verify<Unit>(Ok(), Item: Item)
                    .Then(_ => Contracts.S.Save(Item));
            }
            """;
        var local = new CompilationTest(consumer);
        local.Add(library, "Contracts.cs");
        var producer = new CompilationTest(library, "Contracts").Run();
        var imported = new CompilationTest(consumer, reference: producer.EmitReference(metadataOnly: true));

        // act
        var localResult = local.Run();
        var importedResult = imported.Run();

        // assert
        localResult.AssertValid();
        importedResult.AssertValid();
        Assert.Empty(await localResult.AnalyzeAsync());
        Assert.Empty(await importedResult.AnalyzeAsync());
    }

    [Fact]
    public async Task Link_Should_RejectAnAlternateConstructor_When_ARecordStructHasPositionalInputs()
    {
        // arrange
        var declarations = Library + """
            public static partial class S
            {
                [Step]
                public readonly partial record struct Verify(int Item = 1)
                {
                    private IStep<Unit> Execute() => S.Check(Item);
                }
            }
            """;
        var producer = new CompilationTest(declarations, "ContractLibrary").Run();
        var consumer = Consumer
            .Replace("Contracts.Verify", "Contracts.S.Verify", StringComparison.Ordinal)
            .Replace("CALL", "new Verify()", StringComparison.Ordinal);
        var local = new CompilationTest(consumer);
        local.Add(declarations, "Contracts.cs");
        var imported = new CompilationTest(consumer, reference: producer.EmitReference(metadataOnly: true));

        // act
        var localResult = local.Run();
        var importedResult = imported.Run();

        // assert
        Assert.Equal(["FOAM216", "FOAM401"], localResult.GeneratorDiagnostics.Select(d => d.Id));
        Assert.Equal(["FOAM216", "FOAM401"], importedResult.GeneratorDiagnostics.Select(d => d.Id));
        await localResult.GetSnapshot("Local").MatchMarkdownAsync(TestContext.Current.CancellationToken);
        await importedResult.GetSnapshot("Imported", reference: producer)
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Missing", "")]
    [InlineData(
        "Ambiguous",
        """
            public static class VerifyFactories
            {
                [StepFactory]
                public static Verify Verify([Ensures<Writable>] int item) => new(item);

                [StepFactory]
                public static Verify Verify(long item) => new(1);
            }
            """)]
    public async Task Link_Should_RequireTheProof_When_TheImportedConstructorDoesNotEstablishIt(
        string caseName,
        string factories)
    {
        // arrange
        var declarations = Library + """
            [Step, StepContract]
            public sealed record Verify(int Item) : IStep<Unit>
            {
                private static readonly Plan<Verify, Unit> s_plan = new(
                    PlanNode.LeafAsync<Verify, Unit>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<Unit> IStep<Unit>.Plan => s_plan;

                private System.Threading.Tasks.ValueTask<Result<Unit>> Execute(StepContext context) => new(Ok());
            }

            """ + factories;
        var producer = new CompilationTest(declarations, "ContractLibrary").Run();
        var consumer = Consumer.Replace("CALL", "new Verify(item)", StringComparison.Ordinal);
        var reference = producer.EmitReference(metadataOnly: true);
        var test = new CompilationTest(consumer, reference: reference);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM401", issue.Id);
        Assert.Equal("global::Contracts.Writable", issue.Properties["foam.fact"]);
        await run.GetSnapshot(caseName, reference: producer).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_AllowADefaultStruct_When_ItIsAnOrdinaryValue()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;

            [Step]
            public readonly partial record struct Read(int Item = 1)
            {
                private Result<int> Execute() => Flow.Ok(Item);
            }

            [Step]
            public sealed partial record Render(Read Value)
            {
                private Result<int> Execute() => Flow.Ok(Value.Item);
            }

            [Step]
            public sealed partial record Run
            {
                private IStep<int> Execute() => new Render(default(Read));
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    private static void AssertDeclarationError(RunResult run, string name, string id, string reason)
    {
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal(id, issue.Id);
        Assert.Contains(reason, issue.GetMessage());
        Assert.Equal(("Steps.cs", name), (issue.Location.GetLineSpan().Path,
            ReadSite(run, issue)));
        Assert.Empty(run.Result.GeneratedSources);
    }

    private static string ReadSite(RunResult run, Diagnostic issue)
        => run.Input.SyntaxTrees.Single(tree => tree.FilePath == issue.Location.GetLineSpan().Path)
            .GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan);
}
