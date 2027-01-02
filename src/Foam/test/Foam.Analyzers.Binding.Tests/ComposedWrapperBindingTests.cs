using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public class ComposedWrapperBindingTests
{
    private const string Operands = """
        using Foam;
        using static Foam.Flow;

        namespace Store;

        public sealed record Missing;
        public sealed record Unnamed;

        public static partial class S
        {
            [Step]
            public sealed partial record Read(int Id)
            {
                private Result<int> Execute() => Id < 0 ? Error(new Missing()) : Ok(Id + 1);
            }

            [Step]
            public sealed partial record Name(int Id)
            {
                private Result<string> Execute() => Id == 1 ? Error(new Unnamed()) : Ok("n" + Id);
            }

            [Step]
            public sealed partial record Check(int Id)
            {
                private Result<Unit> Execute() => Id == 1 ? Error(new Unnamed()) : Ok();
            }
        }
        """;

    private const string Wrapper = """
        using Foam;
        using static Foam.Flow;

        namespace App;

        public sealed record Blocked;

        [Step]
        public sealed partial record Gate(bool IsBlocked)
        {
            private Result<Unit> Execute() => IsBlocked ? Error(new Blocked()) : Ok();
        }

        public static partial class S
        {
            [Step]
            public sealed partial record Through<T>(IStep<T> Next, bool IsBlocked)
            {
                private IStep<T> Execute() => new Gate(IsBlocked).Then(Next);
            }
        }
        """;

    private const string Carry = """
        using Foam;

        namespace App;

        public static partial class S
        {
            [Step]
            public sealed partial record Carry<T>(IStep<T> Next)
            {
                private IStep<T> Execute() => Next;
            }
        }
        """;

    [Theory]
    [InlineData("Read(Id).Then(Name(Id + 1))", true, false)]
    [InlineData("Read(Id).Then(value => Name(value))", true, true)]
    [InlineData("Read(Id).Then(value => Store.S.Name(value))", true, false)]
    [InlineData("from value in Read(Id) from name in Name(value) select name", true, false)]
    [InlineData("from value in Read(Id) from name in Name(value) select value", false, false)]
    [InlineData("Read(Id).Do(value => Check(value))", false, true)]
    [InlineData("Read(Id).Do(value => Check(value))", false, false)]
    [InlineData("App.S.Carry(Read(Id).Then(value => Name(value)))", true, false)]
    public async Task Link_Should_RunTheSelectedWrapper_When_TheReceiverIsAComposedStep(
        string expression, bool returnsName, bool isImported)
    {
        // arrange
        var source = $$"""
            using Foam;
            using App;
            using Store;
            using static Store.SExtensions;

            namespace Consumer;

            [Step]
            public sealed partial record Run(int Id, bool IsBlocked)
            {
                private IStep<{{(returnsName ? "string" : "int")}}> Execute() => ({{expression}}).Through(IsBlocked);
            }
            """;
        var producer = isImported ? new CompilationTest(Wrapper, "WrapperLibrary").Run() : null;
        var test = new CompilationTest(source, reference: producer?.EmitReference(metadataOnly: true));
        test.Add(Operands, "Operands.cs");
        if (!isImported)
        {
            test.Add(Wrapper, "Wrapper.cs");
        }
        if (expression.StartsWith("App.S.Carry", StringComparison.Ordinal))
        {
            test.Add(Carry, "Carry.cs");
        }

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();
        var context = new AssemblyLoadContext("ComposedWrapper", isCollectible: true);
        try
        {
            if (producer is not null)
            {
                Load(context, producer);
            }
            var type = Load(context, run).GetType("Consumer.Run", throwOnError: true)!;
            var contract = type.GetCustomAttribute<StepContractAttribute>()!;
            var results = returnsName ? await ExecuteAsync<string>(type) : await ExecuteAsync<int>(type);

            // assert
            Assert.Empty(diagnostics);
            Assert.Equal(["App.Blocked", "Store.Missing", "Store.Unnamed"],
                contract.Errors.Select(error => error.FullName));
            Assert.Equal(["Store.Missing", "Store.Unnamed", returnsName ? "n3" : "3", "App.Blocked"], results);
        }
        finally
        {
            context.Unload();
        }

        if (expression.StartsWith("from", StringComparison.Ordinal) && returnsName)
        {
            await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
        }
    }

    [Theory]
    [InlineData("Read(Id).Through(false).Then(Name(Id + 1))", false, false)]
    [InlineData("Read(Id).Then(value => Name(value).Through(false))", false, true)]
    [InlineData("from value in Read(Id).Through(false) from name in Name(value) select name", true, false)]
    [InlineData("Read(Id).Through(false).Then(value => Name(value))", true, true)]
    [InlineData("App.S.Carry(Read(Id)).Then(Name(Id + 1))", false, false)]
    [InlineData("App.S.Carry(Read(Id)).Then(value => Name(value))", false, true)]
    [InlineData("Read(Id).Then(value => App.S.Carry(Name(value)))", true, false)]
    [InlineData("from value in App.S.Carry(Read(Id)) from name in Name(value) select name", true, true)]
    public async Task Link_Should_KeepNestedWrapperContracts_When_CompositionUsesTheirResults(
        string expression,
        bool importsOperands,
        bool importsWrapper)
    {
        // arrange
        var library = new CompilationTest("namespace Library;", "Library");
        if (importsOperands)
        {
            library.Add(Operands, "Operands.cs");
        }
        if (importsWrapper)
        {
            library.Add(Wrapper, "Wrapper.cs");
            library.Add(Carry, "Carry.cs");
        }
        var producer = library.Run();
        var test = new CompilationTest($$"""
            using Foam;
            using App;
            using Store;
            using static Store.SExtensions;

            namespace Consumer;

            [Step]
            public sealed partial record Run(int Id, bool IsBlocked)
            {
                private IStep<string> Execute() => ({{expression}}).Through(IsBlocked);
            }
            """, reference: producer.EmitReference(metadataOnly: true));
        if (!importsOperands)
        {
            test.Add(Operands, "Operands.cs");
        }
        if (!importsWrapper)
        {
            test.Add(Wrapper, "Wrapper.cs");
            test.Add(Carry, "Carry.cs");
        }

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();
        var context = new AssemblyLoadContext("NestedWrapper", isCollectible: true);
        try
        {
            Load(context, producer);
            var type = Load(context, run).GetType("Consumer.Run", throwOnError: true)!;
            var contract = type.GetCustomAttribute<StepContractAttribute>()!;
            var results = await ExecuteAsync<string>(type);

            // assert
            Assert.Empty(diagnostics);
            Assert.Equal(["App.Blocked", "Store.Missing", "Store.Unnamed"],
                contract.Errors.Select(error => error.FullName));
            Assert.Equal(["Store.Missing", "Store.Unnamed", "n3", "App.Blocked"], results);
        }
        finally
        {
            context.Unload();
        }

        if (!importsOperands
            && importsWrapper
            && expression.StartsWith("App.S.Carry", StringComparison.Ordinal))
        {
            await run.GetSnapshot(reference: producer).MatchMarkdownAsync(TestContext.Current.CancellationToken);
        }
    }

    [Theory]
    [InlineData("Read(Id).OrElse(failure => failure switch { Store.Missing => Flow.Ok(4), _ => failure })")]
    public async Task Link_Should_PreserveTheChildType_When_AWrapperContainsRecovery(string child)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            using App;
            using Store;
            using static Store.SExtensions;

            namespace Consumer;

            [Step]
            public sealed partial record Run(int Id, bool IsBlocked)
            {
                private IStep<string> Execute() =>
                    App.S.Carry({{child}}).Then(value => Name(value)).Through(IsBlocked);
            }
            """);
        test.Add(Operands, "Operands.cs");
        test.Add(Wrapper, "Wrapper.cs");
        test.Add(Carry, "Carry.cs");

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();
        var context = new AssemblyLoadContext("RecoveredChild", isCollectible: true);
        try
        {
            var type = Load(context, run).GetType("Consumer.Run", throwOnError: true)!;
            var contract = type.GetCustomAttribute<StepContractAttribute>()!;
            var results = await ExecuteAsync<string>(type);

            // assert
            Assert.Empty(diagnostics);
            Assert.Equal(["App.Blocked", "Store.Unnamed"], contract.Errors.Select(error => error.FullName));
            Assert.Equal(["n4", "Store.Unnamed", "n3", "App.Blocked"], results);
        }
        finally
        {
            context.Unload();
        }
    }

    [Fact]
    public async Task Link_Should_UseTheSelectedWrapperContract_When_ItsNamespaceImportChanges()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using Store;
            using static Store.SExtensions;

            namespace Consumer;


            [Step]
            public sealed partial record Run(int Id)
            {
                private IStep<string> Execute() => Read(Id).Then(value => Name(value)).Reject();
            }
            """);
        test.Add(Operands, "Operands.cs");
        test.Add(Reject("A", "string"), "A.cs");
        test.Add(Reject("B", "string"), "B.cs");
        test.Add("global using A;", "Alias.cs");
        var before = test.Run();

        // act
        test.Replace("Alias.cs", "global using B;");
        var edited = test.Run();
        var fresh = test.RunFresh();
        test.Replace("Alias.cs", "global using A;");
        var repaired = test.Run();

        // assert
        Assert.Equal(["A", "B", "B", "A"], new[] { before, edited, fresh, repaired }.Select(SelectedWrapper));
        Assert.Equal([[], [], [], []],
            await Task.WhenAll(new[] { before, edited, fresh, repaired }.Select(DiagnosticsAsync)));
        Assert.Equal(["A.Denied", "B.Denied", "B.Denied", "A.Denied"],
            new[] { before, edited, fresh, repaired }.Select(DeclaredWrapperError));
        Assert.Equal(fresh.GetSource("Foam.Root.Consumer.Run"), edited.GetSource("Foam.Root.Consumer.Run"));
        Assert.Equal(before.GetSource("Foam.Root.Consumer.Run"), repaired.GetSource("Foam.Root.Consumer.Run"));
    }

    [Theory]
    [InlineData("Reject", 0, true)]
    [InlineData("Reject<string>", 1, false)]
    public async Task Link_Should_RequireAnUnambiguousWrapperContract_When_TwoAritiesApply(
        string wrapper, int selectedArity, bool isOpaque)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            using A;
            using Store;
            using static Store.SExtensions;

            namespace Consumer;

            [Step]
            public sealed partial record Run(int Id)
            {
                private IStep<string> Execute() => Read(Id).Then(value => Name(value)).{{wrapper}}();
            }
            """);
        test.Add(Operands, "Operands.cs");
        test.Add(Reject("A", "string"), "A.cs");
        test.Add("""
            using Foam;

            namespace A;

            public static partial class Other
            {
                [Step]
                public sealed partial record Reject<T>(IStep<T> Next)
                {
                    private IStep<T> Execute() => Next;
                }
            }
            """, "Generic.cs");

        // act
        var run = test.Run();
        var diagnostics = await DiagnosticsAsync(run);

        // assert
        Assert.Equal(selectedArity, GetSelectedWrapper(run)?.Arity);
        if (isOpaque)
        {
            var issue = Assert.Single(diagnostics);
            Assert.Equal("FOAM202", issue.Id);
            Assert.Contains("matches multiple steps", issue.Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(diagnostics);
        }
        Assert.Empty(run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(issue => issue.Severity >= DiagnosticSeverity.Warning));
    }

    private static string Reject(string ns, string type) => $$"""
        using Foam;
        using static Foam.Flow;

        namespace {{ns}};

        public sealed record Denied;

        [Step]
        public sealed partial record Deny
        {
            private Result<Unit> Execute() => Error(new Denied());
        }

        public static partial class S
        {
            [Step]
            public sealed partial record Reject(IStep<{{type}}> Next)
            {
                private IStep<{{type}}> Execute() => new Deny().Then(Next);
            }
        }
        """;

    private static string? SelectedWrapper(RunResult run)
        => GetSelectedWrapper(run)?.ContainingNamespace.ToDisplayString();

    private static IMethodSymbol? GetSelectedWrapper(RunResult run)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var call = FindReject(run);
        return run.Output.GetSemanticModel(call.SyntaxTree)
            .GetSymbolInfo(call, cancellationToken).Symbol as IMethodSymbol;
    }

    private static InvocationExpressionSyntax FindReject(RunResult run)
        => FindWrapperCall(run, "Reject");

    private static InvocationExpressionSyntax FindWrapperCall(RunResult run, string name)
        => run.Input.SyntaxTrees.First().GetRoot(TestContext.Current.CancellationToken)
            .DescendantNodes().OfType<InvocationExpressionSyntax>().Single(node =>
                node.Expression is MemberAccessExpressionSyntax member && member.Name.Identifier.ValueText == name);

    private static async Task<(string Id, string Message)[]> DiagnosticsAsync(RunResult run)
        => (await run.AnalyzeAsync()).Select(issue => (issue.Id, issue.GetMessage(CultureInfo.InvariantCulture)))
            .ToArray();

    private static string DeclaredWrapperError(RunResult run)
        => run.Output.GetTypeByMetadataName("Consumer.Run")!.GetAttributes()
            .Single(attribute => attribute.AttributeClass?.Name == "StepContractAttribute")
            .ConstructorArguments[0].Values.Select(value => value.Value!.ToString()!)
            .Single(value => value.EndsWith(".Denied", StringComparison.Ordinal));

    private static Assembly Load(AssemblyLoadContext context, RunResult run)
    {
        using var stream = new MemoryStream();
        var emit = run.Output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(emit.Diagnostics.Where(issue => issue.Severity >= DiagnosticSeverity.Warning));
        stream.Position = 0;
        return context.LoadFromStream(stream);
    }

    private static async Task<string[]> ExecuteAsync<T>(Type type)
    {
        var values = new List<string>();
        foreach (var (id, isBlocked) in new[] { (-1, false), (0, false), (2, false), (2, true) })
        {
            var step = (IStep<T>)Activator.CreateInstance(type, id, isBlocked)!;
            var result = await TestExecutor.ExecuteAsync(
                step,
                cancellationToken: TestContext.Current.CancellationToken);
            values.Add(result.IsOk ? result.Value!.ToString()! : result.Error.Type.FullName!);
        }
        return values.ToArray();
    }
}
