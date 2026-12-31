using System.Reflection;
using System.Runtime.Loader;
using Foam.Testing;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;

namespace Foam.Analyzers.Tests;

public class ImportedWrapperGenerationTests
{
    [Theory]
    [InlineData("S.Echo(S.Echo(Flow.Ok<string?>(\"s\" + x)))")]
    [InlineData("Library.S.Echo(Flow.Ok<string?>(\"s\" + x))")]
    public void Generate_Should_PreserveTheForwardedType_When_AWrapperConsumesANullableChild(string child)
    {
        // arrange
        const string wrapper = """
            public static partial class S
            {
                [Step] public sealed partial record Echo<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Child;
                }
            }
            """;
        var reference = new CompilationTest("using Foam; namespace Library; " + wrapper, "Library")
            .Run()
            .EmitReference(metadataOnly: true);
        var test = new CompilationTest(
            $$"""
            using Foam;
            using Library;
            {{wrapper}}
            [Step] public sealed partial record Number(int Value) { private int Execute() => Value; }
            [Step] public sealed partial record Report
            {
                private IStep<int> Execute() => new Number(3).Then(x => {{child}}).Map(s => s?.Length ?? 0);
            }
            """,
            reference: reference);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        run.EmitReference();
    }

    [Theory]
    [InlineData("Guarded", false)]
    [InlineData("Guarded", true)]
    [InlineData("Nested", false)]
    [InlineData("Nested", true)]
    [InlineData("Guarded<int>", true)]
    [InlineData("Guarded", true, "Steps.Read()")]
    [InlineData("NestedGeneric", true, "new Read()", true)]
    [InlineData("Pair", true, "other: new Read(), body: new Read()")]
    [InlineData("Pair", false, "Wrappers.Steps.Guarded(new Read()), new Read()", false, true)]
    [InlineData("Pair", false, "Wrappers.Steps.Guarded(new Read()), Wrappers.Steps.Guarded(new Read())", false, true)]
    [InlineData("Pair", false, "Wrappers.Steps.NestedGeneric(new Read()), new Read()", false, true)]
    [InlineData("Pair", false, "Wrappers.Steps.Guarded(Steps.Read()), Steps.Read()", false, true)]
    [InlineData("NestedGeneric", false, "Wrappers.Steps.Guarded(new Read())", false, true)]
    [InlineData("Guarded", false, "Steps.Echo(42)", false, true)]
    [InlineData("Guarded", false, "new DoWork()", false, true, "Unit")]
    [InlineData("Timeout", false, "new Echo<int>(42)", false, true, "int", true)]
    [InlineData("Timeout", false, "new DoWork()", false, true, "Unit", true)]
    public async Task Generate_Should_CompileTheOutput_When_AnImportedWrapperIsGenericOrNested(
        string factory,
        bool isQuerySource,
        string child = "new Read()",
        bool withAlias = false,
        bool asRoot = false,
        string resultType = "int",
        bool withResilience = false)
    {
        // arrange
        var producer = CreateProducer();
        var reference = producer.EmitReference(metadataOnly: true);
        if (withAlias)
        {
            reference = reference.WithAliases(["external"]);
        }

        var qualifier = withAlias ? "external::Wrappers" : "Wrappers";
        var call = withResilience
            ? $"{child}.{factory}(System.TimeSpan.FromSeconds(5))"
            : $"{qualifier}.Steps.{factory}({child})";
        var expression =
            asRoot ? call
            : isQuerySource ? $"from value in {call} select value + 1" : $"new Forward<int>({call})";
        var consumer = new CompilationTest(
            $$"""
            {{(withAlias ? "extern alias external;" : "")}}
            using Foam;
            {{(withResilience ? "using Foam.Resilience;" : "")}}

            namespace Application;

            [Step]
            public sealed partial record Read
            {
                private int Execute() => 42;
            }

            [Step]
            public sealed partial record Echo<T>(T Value)
            {
                private T Execute() => Value;
            }

            [Step]
            public sealed partial record DoWork
            {
                private async System.Threading.Tasks.Task Execute() => await System.Threading.Tasks.Task.Yield();
            }

            [Step]
            public sealed partial record Forward<T>(IStep<T> Body)
            {
                private IStep<T> Execute() => Body;
            }

            [Step]
            public sealed partial record Report
            {
                private IStep<{{resultType}}> Execute() => {{expression}};
            }
            """,
            reference: reference,
            withResilience: withResilience);

        // act
        var run = consumer.Run();

        // assert
        Assert.Empty(await run.AnalyzeAsync());
        run.EmitReference();
    }

    [Theory]
    [InlineData("x + 2")]
    [InlineData("Identity(x)")]
    public async Task Generate_Should_CloseAnImportedWrapper_When_ItsChildUsesAComputedSlot(string projection)
    {
        var reference = new CompilationTest(
            """
            using Foam;
            namespace Library;
            public static partial class S
            {
                [Step] public sealed partial record Echo<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Child;
                }
            }
            """,
            "Library").Run().EmitReference();
        var test = new CompilationTest(
            $$"""
            using Foam;
            using Library;
            [Step] public sealed partial record Number(int Value)
            {
                private int Execute() => Value;
            }
            [Step] public sealed partial record Report
            {
                private IStep<int> Execute() => new Number(1).Map(x => {{projection}})
                    .Then(y => Library.S.Echo(Flow.Ok(y)));
                private static T Identity<T>(T value) => value;
            }
            """,
            reference: reference);

        var run = test.Run();

        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Contains("global::Library.S.Echo<global::System.Int32>", run.GetSource("Foam.PlanNodes.Report.0"));
        run.EmitReference();
    }

    [Theory]
    [InlineData("")]
    [InlineData("public sealed class T;")]
    public void Generate_Should_InferTheChildType_When_AGenericLeafTakesATypedLambdaParameter(string extra)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using W3;

            namespace Application;

            [Step] public sealed partial record Read { private int Execute() => 42; }
            [Step] public sealed partial record Echo<T>(T Value) { private T Execute() => Value; }
            {{extra}}
            [Step] public sealed partial record Report
            {
                private IStep<int> Execute()
                    => W3.Steps.Guarded<int>(new Read()).Then(x => W3.Steps.Guarded(Steps.Echo(x)));
            }
            """,
            reference: CreateProducer("W3").EmitReference(metadataOnly: true));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData("W3.Steps.Pair<int>(new Read().Pair(new Read()), new Read())", "new Read().Pair(new Read())")]
    [InlineData(
        "W3.Steps.Guarded<int>(new Read()).Then(x => W3.Steps.Guarded(Steps.Echo(Steps.Echo(x))))",
        "W3.Steps.Guarded(Steps.Echo(Steps.Echo(x)))")]
    [InlineData(
        "W3.Steps.Pair<int>(true ? W3.Steps.InnerOpen(new Read()) : W3.Steps.InnerOpen(new Read()), new Read())",
        "true ? W3.Steps.InnerOpen(new Read()) : W3.Steps.InnerOpen(new Read())")]
    [InlineData(
        "W3.Steps.Guarded<int>(new Read()).Then(x => W3.Steps.Guarded(Steps.Echo(Steps.Echo(x))))",
        "W3.Steps.Guarded(Steps.Echo(Steps.Echo(x)))",
        "public sealed class T;")]
    public void Generate_Should_ReportAtTheCall_When_AnImportedTypeStaysOpen(
        string expression,
        string call,
        string extra = "")
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using W3;

            namespace Application;

            [Step] public sealed partial record Read { private int Execute() => 42; }
            [Step] public sealed partial record Echo<T>(T Value) { private T Execute() => Value; }
            {{extra}}
            [Step] public sealed partial record Report { private IStep<int> Execute() => {{expression}}; }
            """,
            reference: CreateProducer("W3").EmitReference(metadataOnly: true));

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM206", diagnostic.Id);
        Assert.Equal(
            call,
            diagnostic
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(diagnostic.Location.SourceSpan));
        if (call.StartsWith("true ?", StringComparison.Ordinal))
        {
            Assert.Equal(
                $"Foam cannot infer the type arguments for '{call}' in 'Application.Report'. "
                    + "The generator cannot verify the constructed factory. Write the factory's type arguments explicitly, or compose the child step directly. "
                    + "See https://chillicream.com/docs/foam/diagnostics/foam206 or docs/diagnostics/foam206.md in the Foam package.",
                diagnostic.GetMessage());
        }
        Assert.DoesNotContain(
            run.Result.GeneratedSources,
            static output =>
                output.HintName.StartsWith("Foam.PlanNodes.Application.Report.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Pair", "Wrappers.Steps.InnerOpen(new Read())")]
    [InlineData("Pair<int>", "Wrappers.Steps.InnerOpen(new Read())")]
    [InlineData("Pair", "Wrappers.Steps.GuardedTagged(new Read(), \"x\")")]
    [InlineData("Pair<int>", "Wrappers.Steps.GuardedTagged(new Read(), \"x\")")]
    [InlineData("Pair", "Wrappers.Steps.InnerOpen(new Read())", true)]
    public void Generate_Should_ReportTheInnerCall_When_AnImportedArgumentTypeIsOpen(
        string factory,
        string innerCall,
        bool nested = false)
    {
        // arrange
        var expression = $"Wrappers.Steps.{factory}({innerCall}, new Read())";
        if (nested)
        {
            expression = $"Wrappers.Steps.Guarded({expression})";
        }
        var test = new CompilationTest(
            $$"""
            using Foam;

            namespace Application;

            [Step]
            public sealed partial record Read
            {
                private int Execute() => 42;
            }

            [Step]
            public sealed partial record Report
            {
                private IStep<int> Execute() => {{expression}};
            }
            """,
            reference: CreateProducer().EmitReference(metadataOnly: true));

        // act
        var run = test.Run();

        // assert
        AssertUnnameableArgument(run, innerCall);
    }

    [Fact]
    public async Task Generate_Should_ReportTheCall_When_AnImportedWrapperTypeCannotBeInferred()
    {
        // arrange
        const string call = "Wrappers.Steps.Map(new Read(), static (int value) => value + 1)";
        const string explicitCall = "Wrappers.Steps.Map<int, int>(new Read(), static (int value) => value + 1)";
        const string source = $$"""
            using Foam;

            namespace Application;

            [Step]
            public sealed partial record Read
            {
                private int Execute() => 42;
            }

            [Step]
            public sealed partial record Report
            {
                private IStep<int> Execute() => {{call}};
            }
            """;
        var reference = CreateProducer().EmitReference(metadataOnly: true);
        var test = new CompilationTest(source, reference: reference);

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM206", diagnostic.Id);
        Assert.Equal(
            call,
            diagnostic
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(diagnostic.Location.SourceSpan));
        Assert.Contains(
            $"Specify the type arguments explicitly: '{explicitCall}'.",
            diagnostic.GetMessage(),
            StringComparison.Ordinal);
        run.EmitReference();

        var repaired = source.Replace(call, explicitCall, StringComparison.Ordinal);
        var repairedRun = new CompilationTest(repaired, reference: reference).Run();
        Assert.Empty(await repairedRun.AnalyzeAsync());
        repairedRun.AssertValid();
    }

    [Theory]
    [InlineData("Erred", "int, Never")]
    [InlineData("Closed", "int")]
    [InlineData("Closed", "int", true)]
    [InlineData("Closed", "int", false, true)]
    [InlineData("Closed", "int", false, false, "new Read().Then(CALL)")]
    [InlineData("Closed", "int", false, false, "from a in CALL select a + 1", "new Read()", 43)]
    [InlineData(
        "Closed",
        "int",
        false,
        false,
        "from a in new Read() let c = a + 1 from b in CALL select b",
        "new Echo<int>(c)",
        43)]
    [InlineData(
        "Closed",
        "int",
        false,
        false,
        "from x in new Read() let y = x + 1 from z in CALL select z",
        "new ReadValue(y)",
        43)]
    [InlineData(
        "Closed",
        "int",
        false,
        false,
        "CALL.Timeout(System.TimeSpan.FromSeconds(5))",
        "new Read()",
        42,
        true)]
    [InlineData(
        "Erred",
        "int, Foam.Never",
        false,
        false,
        "new Read().Then(CALL)",
        "new Read()",
        42,
        false,
        "public sealed class Never;")]
    public async Task Generate_Should_SuggestVerifiedTypeArguments_When_AnImportedWrapperTakesAClosedErrorStep(
        string factory,
        string typeArguments,
        bool nested = false,
        bool asynchronous = false,
        string composition = "CALL",
        string leaf = "new Read()",
        int expected = 42,
        bool resilience = false,
        string extra = "")
    {
        // arrange
        const string source = """
            using Foam;

            namespace Application;

            [Step]
            public sealed partial record Read
            {
                private int Execute() => 42;
            }

            [Step]
            public sealed partial record Report
            {
                private IStep<int> Execute() => CALL;
            }

            [Step] public sealed partial record ReadValue(int Value) { private int Execute() => Value; }
            [Step] public sealed partial record Echo<T>(T Value) { private T Execute() => Value; }
            EXTRA
            """;
        var call = $"Wrappers.Steps.{factory}({leaf})";
        var example = $"Wrappers.Steps.{factory}<{typeArguments}>({leaf})";
        var producer = CreateProducer();
        var reference = producer.EmitReference(metadataOnly: true);
        var expression = nested ? $"Wrappers.Steps.Pair<int>({call}, new Read())" : composition.Replace("CALL", call);
        var authored = source.Replace("CALL", expression).Replace("EXTRA", extra);
        if (resilience)
        {
            authored = "using Foam.Resilience;\n" + authored;
        }

        if (asynchronous)
        {
            authored = authored.Replace(
                "int Execute() => 42",
                "System.Threading.Tasks.ValueTask<int> Execute() => new(42)",
                StringComparison.Ordinal);
        }

        // act
        var run = new CompilationTest(authored, reference: reference, withResilience: resilience).Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM206", diagnostic.Id);
        Assert.Equal(
            call,
            authored.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length));
        const string prefix = "Specify the type arguments explicitly: '";
        var message = diagnostic.GetMessage();
        Assert.Contains(prefix, message, StringComparison.Ordinal);
        var replacement = message.Split(prefix, StringSplitOptions.None)[1].Split("'.", StringSplitOptions.None)[0];
        var span = diagnostic.Location.SourceSpan;
        Assert.Equal(example, replacement);
        var repaired = new CompilationTest(
            authored.Remove(span.Start, span.Length).Insert(span.Start, replacement),
            reference: reference,
            withResilience: resilience).Run();
        Assert.Empty(await repaired.AnalyzeAsync());
        repaired.AssertValid();
        var context = new AssemblyLoadContext("RepairedWrapper", isCollectible: true);
        try
        {
            Load(context, producer);
            var assembly = Load(context, repaired);
            var root = assembly.GetType("Application.Report", throwOnError: true)!;
            using var services = new ServiceCollection().BuildServiceProvider();
            var stepContext = StepRuntime.Default.CreateContext(
                services,
                cancellationToken: TestContext.Current.CancellationToken);
            var compare = typeof(ImportedWrapperGenerationTests).GetMethod(
                nameof(CompareAsync),
                BindingFlags.NonPublic | BindingFlags.Static)!;
            var (value, parity) = await (Task<(object, PlanParityReport)>)
                compare.MakeGenericMethod(root, typeof(int)).Invoke(null, [stepContext])!;
            Assert.Equal(expected, value);
            Assert.True(parity.HasCompiledRoot);
            Assert.Empty(parity.Differences);
        }
        finally
        {
            context.Unload();
        }
    }

    [Fact]
    public void Generate_Should_RejectTheCalleeParameter_When_TheOwnerHasAParameterWithTheSameName()
    {
        // arrange
        const string call = "Wrappers.Steps.Guarded(Steps.Echo(Steps.Echo(x)))";
        var test = new CompilationTest(
            $$"""
            using Foam;
            namespace Application;

            [Step] public sealed partial record Read { private int Execute() => 42; }
            [Step] public sealed partial record Echo<T>(T Value) { private T Execute() => Value; }
            [Step] public sealed partial record G<T>(IStep<T> Child, T Value)
            {
                private IStep<T> Execute() => Child.Then(Wrappers.Steps.Guarded<int>(new Read())
                    .Then(x => {{call}})).Map(_ => Value);
            }
            """,
            reference: CreateProducer().EmitReference(metadataOnly: true));

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM206", diagnostic.Id);
        Assert.Equal(
            call,
            diagnostic
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(diagnostic.Location.SourceSpan));
    }

    // The child has the type of the earlier value, not the type parameter that has the same name in the owner.
    [Theory]
    [InlineData("Wrappers.Steps.Guarded<int>(Steps.Echo(x))")]
    [InlineData("Wrappers.Steps.Guarded(Steps.Echo(x))")]
    public async Task Generate_Should_InferTheTypeOfTheChild_When_TheOwnerHasAParameterWithTheSameName(string call)
    {
        // arrange
        var producer = CreateProducer();
        var test = new CompilationTest(
            $$"""
            using Foam;
            namespace Application;

            [Step] public sealed partial record Read { private int Execute() => 42; }
            [Step] public sealed partial record Echo<T>(T Value) { private T Execute() => Value; }
            [Step] public sealed partial record G<T>(IStep<T> Child, T Value)
            {
                private IStep<T> Execute()
                    => Child.Then(new Read().Then(x => {{call}})).Map(y => y == 42 ? Value : default!);
            }
            [Step] public sealed partial record Report { private IStep<int> Execute() => Steps.G(new Read(), 7); }
            """,
            reference: producer.EmitReference(metadataOnly: true));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        await AssertParityAsync(producer, run, 7);
    }

    [Fact]
    public async Task Generate_Should_AcceptTheOwnerTypeParameter_When_AnImportedWrapperTakesAGenericChild()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            namespace Application;

            [Step] public sealed partial record G<T>(IStep<T> Child)
            {
                private IStep<T> Execute() => Wrappers.Steps.Guarded(Child);
            }
            """,
            reference: CreateProducer().EmitReference(metadataOnly: true));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Fact]
    public void Generate_Should_KeepRecordParameterOrder_When_AWrapperFactoryIsImported()
    {
        // arrange
        var library = new CompilationTest(
            """
            using Foam;
            namespace Library;
            public static partial class S
            {
                [Step] public sealed partial record Inspect<TValue, TData>(IStep<TValue> Child, TData Data)
                {
                    private IStep<TValue> Execute() => Child;
                }
            }
            """,
            "FactoryLibrary").Run().EmitReference(metadataOnly: true);
        var consumer = new CompilationTest(
            """
            using Foam;
            using Library;
            [Step] public sealed partial record Report
            {
                private IStep<int> Execute() => Flow.Ok(3)
                    .Then(x => Library.S.Inspect<string?, int>(Flow.Ok<string?>("v" + x), x))
                    .Map(s => s?.Length ?? 0);
            }
            """,
            reference: library);

        // act
        var run = consumer.Run();

        // assert
        run.AssertValid();
        var factory = Assert.Single(
            run.Input.GetTypeByMetadataName("Library.SExtensions")!.GetMembers("Inspect").OfType<IMethodSymbol>());
        var result = Assert.IsType<INamedTypeSymbol>(factory.ReturnType, exactMatch: false);
        Assert.Equal(
            factory.TypeParameters.ToArray(),
            result.TypeArguments.OfType<ITypeParameterSymbol>().ToArray(),
            SymbolEqualityComparer.Default);
        Assert.Contains("ParameterNode<global::System.String?> Variable_s", run.GetSource("Foam.PlanNodes.Report.0"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_ReportNothing_When_AnImportedFactoryReordersItsTypeParameters(
        bool explicitArguments)
    {
        // arrange
        var producer = CreateProducer();
        var resultType = explicitArguments ? "long" : "int";
        var factory = explicitArguments ? "MapSwapped<long, int>" : "MapSwapped";
        var pair = explicitArguments ? "Pair<long>" : "Pair";
        var other = explicitArguments ? "new ReadLong()" : "new Read()";
        var consumer = new CompilationTest(
            $$"""
            using Foam;
            namespace Application;

            [Step] public sealed partial record Read { private int Execute() => 42; }
            [Step] public sealed partial record ReadLong { private long Execute() => 9; }
            [Step] public sealed partial record Report
            {
                private IStep<{{resultType}}> Execute() => Wrappers.Steps.{{pair}}(
                    Wrappers.Steps.{{factory}}(new Read(), static (int value) => value + 1), {{other}});
            }
            """,
            reference: producer.EmitReference(metadataOnly: true));

        // act
        var run = consumer.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        if (explicitArguments)
        {
            await AssertParityAsync(producer, run, 43L);
        }
        else
        {
            await AssertParityAsync(producer, run, 43);
        }
    }

    [Theory]
    [InlineData("Wrappers.Steps.Pair(CALL, new Read())", "InnerOpen", "int", "new Read()")]
    [InlineData("Wrappers.Steps.Pair<int>(CALL, new Read())", "InnerOpen", "int", "new Read()")]
    [InlineData("Wrappers.Steps.Pair(other: CALL, body: new Read())", "InnerOpen", "int", "new Read()")]
    [InlineData("Wrappers.Steps.Pair((CALL), new Read())", "InnerOpen", "int", "new Read()")]
    [InlineData("Wrappers.Steps.Pair(CALL!, new Read())", "InnerOpen", "int", "new Read()")]
    [InlineData("Wrappers.Steps.Pair<int>(CALL!, new Read())", "InnerOpen", "int", "new Read()")]
    [InlineData("Wrappers.Steps.Pair<int>((CALL)!, new Read())", "InnerOpen", "int", "new Read()")]
    [InlineData("Wrappers.Steps.Pair<int>(CALL, new Read())", "InnerOpen", "int", "new ReadTask()")]
    [InlineData(
        "Wrappers.Steps.Guarded(Wrappers.Steps.Pair<int>(CALL, new Read()))"
            + ".Timeout(System.TimeSpan.FromSeconds(5))",
        "InnerOpen",
        "int",
        "new Read()",
        true)]
    [InlineData("Wrappers.Steps.Pair(CALL, new Read())", "GuardedTagged", "int, string", "new Read(), \"x\"")]
    [InlineData("Wrappers.Steps.Pair<int>(CALL, new Read())", "GuardedTagged", "int, string", "new Read(), \"x\"")]
    [InlineData("Wrappers.Steps.Pair(CALL, new Read())", "PairInner", "int", "new Read(), new Read()")]
    [InlineData("Wrappers.Steps.Pair<int>(CALL, new Read())", "PairInner", "int", "new Read(), new Read()")]
    public async Task Generate_Should_OfferTypeAdvice_When_TheExplicitFactoryProducesAnEquivalentPlan(
        string composition,
        string factory,
        string typeArguments,
        string arguments,
        bool resilience = false)
    {
        // arrange
        const string source = """
            using Foam;
            namespace Application;

            [Step] public sealed partial record Read { private int Execute() => 42; }
            [Step] public sealed partial record ReadTask
            {
                private System.Threading.Tasks.Task<int> Execute() => System.Threading.Tasks.Task.FromResult(6);
            }
            [Step] public sealed partial record Report { private IStep<int> Execute() => COMPOSITION; }
            """;
        var producer = CreateProducer();
        var reference = producer.EmitReference(metadataOnly: true);
        var call = $"Wrappers.Steps.{factory}({arguments})";
        var explicitCall = $"Wrappers.Steps.{factory}<{typeArguments}>({arguments})";
        var original = source.Replace("COMPOSITION", composition.Replace("CALL", call));
        if (resilience)
        {
            original = "using Foam.Resilience;\n" + original;
        }

        var explicitlyTyped = original.Replace(call, explicitCall, StringComparison.Ordinal);

        // act
        var unresolved = new CompilationTest(original, reference: reference, withResilience: resilience).Run();
        var repaired = new CompilationTest(explicitlyTyped, reference: reference, withResilience: resilience).Run();
        var analyzer = await repaired.AnalyzeAsync();

        // assert
        var diagnostic = Assert.Single(unresolved.GeneratorDiagnostics);
        Assert.Equal("FOAM206", diagnostic.Id);
        Assert.Contains(
            $"Specify the type arguments explicitly: '{explicitCall}'.",
            diagnostic.GetMessage(),
            StringComparison.Ordinal);
        repaired.AssertValid();
        Assert.Empty(analyzer);
        await AssertParityAsync(producer, repaired, arguments == "new ReadTask()" ? 6 : 42);
    }

    [Theory]
    [InlineData("OrElse(f => f switch { Lost => Wrappers.Steps.Pair<int>(CALL!, new Read()), _ => f })", "Guarded")]
    [InlineData("OrElse(f => Wrappers.Steps.Pair<int>(CALL!, new Read()))", "Guarded")]
    [InlineData("OrElse(f => Wrappers.Steps.Pair(CALL, new Read()))", "InnerOpen")]
    [InlineData("OrElse(f => f switch { Lost => Wrappers.Steps.Pair(CALL, new Read()), _ => f })", "InnerOpen")]
    public async Task Generate_Should_OfferTypeAdvice_When_ARecoveryCallbackHasACleanRepair(
        string recovery,
        string factory)
    {
        // arrange
        var producer = CreateProducer();
        var reference = producer.EmitReference(metadataOnly: true);
        var call = $"Wrappers.Steps.{factory}(new Read())";
        var repair = $"Wrappers.Steps.{factory}<int>(new Read())";
        var original = $$"""
            using Foam;
            namespace Application;

            public sealed record Lost;
            [Step] public sealed partial record Fails(int Id)
            {
                private Result<int> Execute() => Id == 0 ? Flow.Error(new Lost()) : Flow.Ok(Id);
            }
            [Step] public sealed partial record Read { private int Execute() => 42; }
            [Step] public sealed partial record Report
            {
                private IStep<int> Execute() => new Fails(0).{{recovery.Replace(
                "CALL",
                call,
                StringComparison.Ordinal)}};
            }
            """;

        // act
        var unresolved = new CompilationTest(original, reference: reference).Run();
        var repaired = new CompilationTest(
            original.Replace(call, repair, StringComparison.Ordinal),
            reference: reference).Run();

        // assert
        var diagnostic = Assert.Single(unresolved.GeneratorDiagnostics);
        Assert.Equal("FOAM206", diagnostic.Id);
        Assert.Contains(
            $"Specify the type arguments explicitly: '{repair}'.",
            diagnostic.GetMessage(),
            StringComparison.Ordinal);
        repaired.AssertValid();
        Assert.Empty(await repaired.AnalyzeAsync());
        await AssertParityAsync(producer, repaired, 42);
    }

    public static MatrixTheoryData<string, bool> SuppressedFactoryPlaces
        => new(
            [
                "CALL",
                "WRAPPERS.Pair<int>(CALL, OTHER)",
                "WRAPPERS.FixedPair(CALL, OTHER)",
                "Flow.Ok(0).Then(_ => CALL)",
                "Flow.Ok(0).Then(_ => WRAPPERS.Pair<int>(CALL, OTHER))",
                "from n in Flow.Ok(0) from value in CALL select value",
                "from n in Flow.Ok(0) from value in WRAPPERS.Pair<int>(CALL, OTHER) select value",
                "UseOther ? Flow.Ok(0) : CALL",
                "UseOther ? Flow.Ok(0) : WRAPPERS.Pair<int>(CALL, OTHER)",
                "new Fails().OrElse(f => CALL)",
                "new Fails().OrElse(f => WRAPPERS.Pair<int>(CALL, OTHER))",
                "new Fails().OrElse(f => f switch { Lost => WRAPPERS.Pair<int>(CALL, OTHER), _ => f })"
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(SuppressedFactoryPlaces))]
    public void Generate_Should_KeepTheSameTypeAdvice_When_AFactoryCallIsSuppressed(string plan, bool imported)
    {
        // arrange
        const string library = """
            using Foam;
            namespace Wrappers;

            public static partial class S
            {
                [Step] public sealed partial record Guarded<T>(IStep<T> Body)
                {
                    private IStep<T> Execute() => Body;
                }
                [Step] public sealed partial record Pair<T>(IStep<T> Body, int Label)
                {
                    private IStep<T> Execute() => Body;
                }
                [Step] public sealed partial record FixedPair(IStep<int> Body, int Label)
                {
                    private IStep<int> Execute() => Body;
                }
            }
            """;
        var reference = imported ? CreateProducer().EmitReference(metadataOnly: true) : null;
        var factory = imported ? "Wrappers.Steps" : "Wrappers.S";
        var composition = plan.Replace("WRAPPERS", factory, StringComparison.Ordinal)
            .Replace("OTHER", imported ? "new Read()" : "1", StringComparison.Ordinal);
        var call = $"{factory}.Guarded(new Read())";

        // act
        var plain = Compile(composition.Replace("CALL", call, StringComparison.Ordinal));
        var suppressed = Compile(composition.Replace("CALL", "(" + call + ")!", StringComparison.Ordinal));

        // assert
        var expected = Diagnostics(plain);
        Assert.Equal(expected, Diagnostics(suppressed));
        if (imported && plan.Contains("WRAPPERS", StringComparison.Ordinal))
        {
            Assert.Equal(
                (
                    "FOAM206",
                    $"Foam cannot infer the type arguments for '{call}' in 'Application.Report'. "
                        + "Specify the type arguments explicitly: 'Wrappers.Steps.Guarded<int>(new Read())'. "
                        + "See https://chillicream.com/docs/foam/diagnostics/foam206 or docs/diagnostics/foam206.md in the Foam package."),
                Assert.Single(expected));
        }
        else
        {
            plain.AssertValid();
            suppressed.AssertValid();
        }

        RunResult Compile(string execution)
        {
            var test = new CompilationTest(
                $$"""
                using Foam;
                {{(imported ? "" : "using Wrappers;")}}
                namespace Application;

                public sealed record Lost;
                [Step] public sealed partial record Fails { private Result<int> Execute() => Flow.Error(new Lost()); }
                [Step] public sealed partial record Read { private int Execute() => 42; }
                [Step] public sealed partial record Report(bool UseOther)
                {
                    private IStep<int> Execute() => {{execution}};
                }
                """,
                reference: reference);
            if (!imported)
            {
                test.Add(library, "Wrappers.cs");
            }
            return test.Run(allowAuthoredErrors: true);
        }

        static (string Id, string Message)[] Diagnostics(RunResult run)
            => run.GeneratorDiagnostics.Select(static diagnostic => (diagnostic.Id, diagnostic.GetMessage())).ToArray();
    }

    [Theory]
    [MemberData(nameof(SuppressedFactoryPlaces))]
    public void Generate_Should_RejectTheSameCall_When_AnUncheckedFactoryCannotInferItsType(string plan, bool imported)
    {
        // arrange
        const string library = """
            using Foam;
            namespace Wrappers;

            public sealed class Writable;
            public sealed record Project(int Id);
            [Step] public sealed partial record Check([Ensures<Writable>] Project Project)
            {
                private static bool IsWritable([Proves<Writable>] Project project) => true;

                private IStep<Unit> Execute() => IsWritable(Project) ? Flow.Ok() : Flow.Error("unchecked");
            }
            public static partial class S
            {
                [Step] public sealed partial record ReadAs<T>([Requires<Writable>] Project Project)
                {
                    private T Execute() => default!;
                }
                [Step] public sealed partial record Pair<T>(IStep<T> Body, int Label)
                {
                    private IStep<T> Execute() => Body;
                }
                [Step] public sealed partial record FixedPair(IStep<int> Body, int Label)
                {
                    private IStep<int> Execute() => Body;
                }
            }
            """;
        var reference = imported ? new CompilationTest(library, "Wrappers").Run().EmitReference() : null;
        var composition = plan.Replace("WRAPPERS", "Wrappers.S", StringComparison.Ordinal)
            .Replace("OTHER", "1", StringComparison.Ordinal);
        const string call = "Wrappers.S.ReadAs(Project)";

        // act
        var plain = Compile(composition.Replace("CALL", call, StringComparison.Ordinal));
        var suppressed = Compile(composition.Replace("CALL", call + "!", StringComparison.Ordinal));
        var repaired = Compile(
            composition.Replace("CALL", "Wrappers.S.ReadAs<int>(Project)!", StringComparison.Ordinal));

        // assert
        Assert.Equal(["CS0411", "FOAM206", "FOAM401"], plain);
        Assert.Equal(plain, suppressed);
        Assert.Equal(["FOAM401"], repaired);

        string[] Compile(string execution)
        {
            var test = new CompilationTest(
                $$"""
                using Foam;
                using Wrappers;
                namespace Application;

                public sealed record Lost;
                [Step] public sealed partial record Fails { private Result<int> Execute() => Flow.Error(new Lost()); }
                [Step] public sealed partial record Read { private int Execute() => 42; }
                [Step] public sealed partial record Report(Project Project, bool UseOther)
                {
                    private IStep<int> Execute() => {{execution}};
                }
                """,
                reference: reference);
            if (!imported)
            {
                test.Add(library, "Wrappers.cs");
            }
            var run = test.Run(allowAuthoredErrors: true);
            return run
                .GeneratorDiagnostics.Concat(run.Output.GetDiagnostics(TestContext.Current.CancellationToken))
                .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
                .Select(static diagnostic => diagnostic.Id)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToArray();
        }
    }

    [Fact]
    public async Task Generate_Should_ReportTheCall_When_ADoCallbackSuppressesAnUnresolvedType()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            [Step] public sealed partial record Read { private int Execute() => 42; }
            [Step] public sealed partial record Echo<T>(T Value) { private T Execute() => Value; }
            [Step] public sealed partial record Report
            {
                private IStep<int> Execute() => new Read().Do(x =>
                    Wrappers.Steps.Pair(Wrappers.Steps.InnerOpen(new Echo<int>(x)), new Read())!);
            }
            """,
            reference: CreateProducer().EmitReference(metadataOnly: true));

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM206", diagnostic.Id);
        Assert.Contains(
            "Wrappers.Steps.InnerOpen(new Echo<int>(x))",
            diagnostic.GetMessage(),
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            static item => item.Id == "CS0246");
        Assert.Contains(await run.AnalyzeAsync(), static item => item.Id == "FOAM208");
    }

    [Theory]
    [InlineData("Wrappers.Steps.Pair<int>(Wrappers.Steps.Closed(new Read()), new Read().Pair(new Read()))")]
    [InlineData("Wrappers.Steps.Closed(new Holds(Flow.Ok(42)))")]
    [InlineData("new Read().Do(Wrappers.Steps.Closed(new Read()))")]
    [InlineData("new Read().Do(x => Wrappers.Steps.Pair(Wrappers.Steps.InnerOpen(new Echo<int>(x)), new Read()))")]
    [InlineData(
        "Wrappers.Steps.Map(new Read(), (int value) => value)"
            + ".Then(value => Wrappers.Steps.Guarded(Steps.Echo(Steps.Echo(value))))")]
    [InlineData("Wrappers.Steps.Zip(Wrappers.Steps.Closed(new Read()), new Read(), (int a, int b) => a + b)")]
    public void Generate_Should_OmitExplicitTypeAdvice_When_TheRepairedCompositionCannotBeVerified(string expression)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using Wrappers;

            namespace Application;

            [Step] public sealed partial record Read(int Value = 42) { private int Execute() => Value; }
            [Step] public sealed partial record Holds(IStep<int> Child) { private int Execute() => 42; }
            [Step] public sealed partial record Echo<T>(T Value) { private T Execute() => Value; }
            [Step] public sealed partial record Report { private IStep<int> Execute() => {{expression}}; }
            """,
            reference: CreateProducer().EmitReference(metadataOnly: true));

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics, static diagnostic => diagnostic.Id == "FOAM206");
        Assert.DoesNotContain(
            "Specify the type arguments explicitly:",
            diagnostic.GetMessage(),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Generate_Should_OmitExplicitTypeAdvice_When_TheArgumentsWouldViolateANullableConstraint()
    {
        // arrange
        var test = new CompilationTest(
            """
            #nullable enable
            using Foam;
            namespace Application;

            [Step] public sealed partial record ReadText { private string? Execute() => null; }
            [Step] public sealed partial record Report
            {
                private IStep<string?> Execute() => Wrappers.Steps.ClassClosed(new ReadText());
            }
            """,
            reference: CreateProducer().EmitReference(metadataOnly: true));

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM206", diagnostic.Id);
        Assert.DoesNotContain(
            "Specify the type arguments explicitly:",
            diagnostic.GetMessage(),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Generate_Should_OmitExplicitTypeAdvice_When_AnImportedWrapperConstraintCanRejectTheArgument()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;

            namespace Application;

            [Step]
            public sealed partial record ReadText
            {
                private string Execute() => "text";
            }

            [Step]
            public sealed partial record Report
            {
                private IStep<string> Execute() => Wrappers.Steps.Constrained(new ReadText());
            }
            """,
            reference: CreateProducer().EmitReference(metadataOnly: true));

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM206", diagnostic.Id);
        Assert.Contains(
            "The generator cannot verify the constructed factory. Write the factory's type arguments explicitly, or compose the child step directly.",
            diagnostic.GetMessage(),
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "Specify the type arguments explicitly:",
            diagnostic.GetMessage(),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("new Forward<int>(Wrappers.Steps.Guarded(new Read()))", 42)]
    [InlineData("Wrappers.Steps.Pair(Wrappers.Steps.Guarded(new Read()), new Read())", 42)]
    [InlineData("Wrappers.Steps.Pair(Steps.Read(), Steps.Fine())", 42)]
    [InlineData("Wrappers.Steps.Pair(other: Steps.Fine(), body: Steps.Read())", 42)]
    [InlineData(
        "Wrappers.Steps.Pair(Steps.Echo<string?>(null), Flow.Ok<string?>(\"label\")).Map(value => value?.Length ?? 0)",
        0)]
    [InlineData("Wrappers.Steps.LabeledPair(label: Steps.Echo(1), body: Steps.Read(), other: Steps.Fine())", 42)]
    [InlineData("Wrappers.Steps.LabeledPair(Steps.Read(), Steps.Echo(1), Steps.Fine())", 42)]
    [InlineData("Wrappers.Steps.LabeledPair(body: Steps.Read(), other: Steps.Fine(), label: Steps.Echo(1))", 42)]
    [InlineData("Wrappers.Steps.Pair((IStep<int>)Wrappers.Steps.Guarded(new Read()), new Read())", 42)]
    [InlineData("Wrappers.Steps.Pair(((IStep<int>)Wrappers.Steps.Guarded(new Read()))!, new Read())", 42)]
    [InlineData("Wrappers.Steps.Pair(Wrappers.Steps.Guarded(new Read()) as IStep<int>, new Read())", 42)]
    [InlineData("Wrappers.Steps.Pair(Wrappers.Steps.Erred<int, Fails.Error>(new Fails(1)), new Read())", 1)]
    [InlineData(
        "Wrappers.Steps.Pair(new Read().Timeout<int>(System.TimeSpan.FromSeconds(5)), new Read())",
        42,
        false,
        true)]
    [InlineData("new Echo<int>(42).Timeout(System.TimeSpan.FromSeconds(5))", 42, false, true)]
    [InlineData("Wrappers.Steps.NestedGeneric(Wrappers.Steps.Guarded(new Read()))", 42)]
    [InlineData("Wrappers.Steps.Guarded(Steps.Echo(42))", 42)]
    [InlineData("Wrappers.Steps.Guarded(Wrappers.Steps.Pair(new Read(), new Read()))", 42)]
    [InlineData(
        "ProbeLib.Steps.Pick(ProbeLib.Steps.Pick(new NeedsA(), new Fine()), new Fine())",
        1,
        false,
        false,
        null,
        "ProbeLib")]
    [InlineData(
        "ProbeLib.Steps.PickLast(new Fine(), ProbeLib.Steps.PickLast(new Fine(), new NeedsA()))",
        1,
        false,
        false,
        null,
        "ProbeLib")]
    [InlineData(
        "ProbeLib.Steps.PickLast(new Fine(), ProbeLib.Steps.Pick(new NeedsA(), new Fine()))",
        1,
        false,
        false,
        null,
        "ProbeLib")]
    [InlineData(
        "ProbeLib.Steps.PickLast(new NeedsA(), ProbeLib.Steps.PickLast(new Fine(), new Fine()))",
        3,
        false,
        false,
        null,
        "ProbeLib")]
    [InlineData(
        "ProbeLib.Steps.Pick(new Fine(), ProbeLib.Steps.Pick(new NeedsA(), new Fine()))",
        3,
        false,
        false,
        null,
        "ProbeLib")]
    [InlineData(
        "Extras.Steps.Pair(Extras.Steps.Pair(new Read(), new Read()), new Read())",
        42,
        false,
        false,
        null,
        "Extras")]
    [InlineData("Wrappers.Steps.Guarded(new DoWork())", null)]
    [InlineData("new DoWork().Timeout(System.TimeSpan.FromSeconds(5))", null, false, true)]
    [InlineData("new Read().Nested()", 42)]
    [InlineData("from value in new Read().Nested() select value + 1", 43)]
    [InlineData("new Read().Nested()", 42, true)]
    [InlineData(
        "Wrappers.Steps.Pair(Wrappers.Steps.InnerOpen(new Read()), new Read())",
        42,
        false,
        false,
        "Wrappers.Steps.InnerOpen(new Read())")]
    [InlineData(
        "Wrappers.Steps.Pair<int>(Wrappers.Steps.InnerOpen(new Read()), new Read())",
        42,
        false,
        false,
        "Wrappers.Steps.InnerOpen(new Read())")]
    [InlineData(
        "Wrappers.Steps.Pair(Wrappers.Steps.GuardedTagged(new Read(), \"x\"), new Read())",
        42,
        false,
        false,
        "Wrappers.Steps.GuardedTagged(new Read(), \"x\")")]
    [InlineData(
        "Wrappers.Steps.Pair<int>(Wrappers.Steps.GuardedTagged(new Read(), \"x\"), new Read())",
        42,
        false,
        false,
        "Wrappers.Steps.GuardedTagged(new Read(), \"x\")")]
    [InlineData("new Read().Then(Wrappers.Steps.Guarded(new Read()))", 42)]
    [InlineData("new Read().OrElse(Wrappers.Steps.Guarded(new Read()))", 42, false, false, null, "Wrappers", "FOAM309")]
    [InlineData("new Read().Do(Wrappers.Steps.Guarded(new Read()))", 42)]
    [InlineData("new Read().Then(Wrappers.Steps.Pair(new Read(), new Read()))", 42)]
    [InlineData(
        "new Read().OrElse(Wrappers.Steps.Pair(new Read(), new Read()))",
        42,
        false,
        false,
        null,
        "Wrappers",
        "FOAM309")]
    [InlineData("Flow.Provide(Wrappers.Steps.Guarded(new Read()), \"res\")", 42)]
    [InlineData("new Read().Finally(Wrappers.Steps.Guarded(new DoWork()))", 42)]
    [InlineData("new Read().Then(Wrappers.Steps.Guarded(Steps.Echo(1)))", 1)]
    [InlineData("Flow.Using(Wrappers.Steps.Guarded(new OpenRes()), r => new Echo<int>(r.V))", 5)]
    [InlineData(
        "new Read().Then(new Read().Timeout(System.TimeSpan.FromSeconds(5)))",
        42,
        false,
        true)]
    [InlineData(
        "new Read().OrElse(new Read().Timeout(System.TimeSpan.FromSeconds(5)))",
        42,
        false,
        true,
        null,
        "Wrappers",
        "FOAM309")]
    [InlineData("Wrappers.Steps.Pair(new Read(), new Read()).Then(Wrappers.Steps.Guarded(new Read()))", 42)]
    [InlineData("new Read().Then(Wrappers.Steps.Guarded(new Read())).Map(v => v + 1)", 43)]
    [InlineData(
        "new Read().Do(new DoWork().Timeout(System.TimeSpan.FromSeconds(5)))",
        42,
        false,
        true)]
    [InlineData(
        "W3.Steps.Pair(W3.Steps.Pair<int>(W3.Steps.Pair(new Read(), new Read()), new Read()), new Read())",
        42,
        false,
        false,
        null,
        "W3")]
    [InlineData(
        "W3.Steps.Pair(W3.Steps.Guarded(W3.Steps.Guarded(new Read())), new Read())",
        42,
        false,
        false,
        null,
        "W3")]
    [InlineData("new Read().Then(Wrappers.Steps.Guarded(Steps.Read()))", 42)]
    [InlineData("Wrappers.Steps.Guarded(new Read()).Then(Wrappers.Steps.Guarded(new Read()))", 42)]
    [InlineData("new Read().Then(Wrappers.Steps.NestedGeneric(new Read()))", 42)]
    [InlineData("new Read().NestedGeneric()", 42)]
    [InlineData("new Read().NestedGeneric<int>()", 42)]
    [InlineData(
        "Flow.Provide(new Read().Timeout(System.TimeSpan.FromSeconds(5)), \"r\")",
        42,
        false,
        true)]
    [InlineData(
        "new Read().Then(Wrappers.Steps.Guarded(new Read()).Timeout(System.TimeSpan.FromSeconds(5)))",
        42,
        false,
        true)]
    [InlineData(
        "new Read().OrElse(Wrappers.Steps.Pair(Wrappers.Steps.Guarded(new Read()), new Read()))",
        42,
        false,
        false,
        null,
        "Wrappers",
        "FOAM309")]
    [InlineData(
        "new Read().Finally(new DoWork().Timeout(System.TimeSpan.FromSeconds(5)))",
        42,
        false,
        true,
        null,
        "Wrappers",
        "FOAM503")]
    [InlineData(
        "new Read().Finally(new DoWork().Timeout(System.TimeSpan.FromSeconds(5)).OrElse(new DoWork()))",
        42,
        false,
        true,
        null,
        "Wrappers",
        "FOAM304")]
    public async Task RunAsync_Should_MatchTheUncompiledPlan_When_UsingAnImportedWrapper(
        string expression,
        int? expected,
        bool withAlias = false,
        bool withResilience = false,
        string? unnameableArgument = null,
        string producerName = "Wrappers",
        string? expectedDiagnostic = null)
    {
        // arrange
        var producer = CreateProducer(producerName);
        var reference = producer.EmitReference(metadataOnly: true);
        if (withAlias)
        {
            reference = reference.WithAliases(["external"]);
        }

        var resultType = expected.HasValue ? typeof(int) : typeof(Unit);
        var consumer = new CompilationTest(
            $$"""
            {{(withAlias ? "extern alias external; using external::Wrappers;" : $"using {producerName};")}}
            using Foam;
            {{(withResilience ? "using Foam.Resilience;" : "")}}

            namespace Application;

            [Step]
            public sealed partial record Read
            {
                private int Execute() => 42;
            }

            [Step]
            public sealed partial record Echo<T>(T Value)
            {
                private T Execute() => Value;
            }

            [Step]
            public sealed partial record Forward<T>(IStep<T> Body)
            {
                private IStep<T> Execute() => Body;
            }

            [Step]
            public sealed partial record DoWork
            {
                private async System.Threading.Tasks.Task Execute() => await System.Threading.Tasks.Task.Yield();
            }

            public sealed class Res : System.IDisposable
            {
                public int V => 5;
                public void Dispose() { }
            }

            [Step]
            public sealed partial record OpenRes
            {
                private Res Execute() => new();
            }

            public sealed class SvcA;
            public sealed record Denied;

            [Step]
            public sealed partial record Fails(int Value)
            {
                private Result<int> Execute() => Value != 0 ? Flow.Ok(Value) : Flow.Error(new Denied());
            }

            [Step]
            public sealed partial record NeedsA
            {
                private int Execute(SvcA service) => 1;
            }

            [Step]
            public sealed partial record Fine
            {
                private int Execute() => 3;
            }

            [Step]
            public sealed partial record Report
            {
                private IStep<{{(expected.HasValue ? "int" : "Unit")}}> Execute() => {{expression}};
            }
            """,
            reference: reference,
            withResilience: withResilience).Run();
        if (!consumer.GeneratorDiagnostics.IsEmpty && unnameableArgument is not null)
        {
            AssertUnnameableArgument(consumer, unnameableArgument);
            return;
        }

        if (expectedDiagnostic is { } warningOrError)
        {
            var diagnostic = Assert.Single(consumer.GeneratorDiagnostics);
            Assert.Equal(warningOrError, diagnostic.Id);
            if (warningOrError == "FOAM503")
            {
                consumer.EmitReference();
                return;
            }
            Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        }
        else
        {
            consumer.AssertValid();
        }

        var context = new AssemblyLoadContext("ImportedWrapperParity", isCollectible: true);
        try
        {
            Load(context, producer);
            var assembly = Load(context, consumer);
            var root = assembly.GetType("Application.Report", throwOnError: true)!;
            var serviceType = assembly.GetType("Application.SvcA", throwOnError: true)!;
            using var services = new ServiceCollection().AddSingleton(serviceType).BuildServiceProvider();
            var stepContext = StepRuntime.Default.CreateContext(
                services,
                cancellationToken: TestContext.Current.CancellationToken);
            var compare = typeof(ImportedWrapperGenerationTests).GetMethod(
                nameof(CompareAsync),
                BindingFlags.NonPublic | BindingFlags.Static)!;

            // act
            var (value, parity) = await (Task<(object, PlanParityReport)>)
                compare.MakeGenericMethod(root, resultType).Invoke(null, [stepContext])!;

            // assert
            Assert.Equal(expected is { } number ? (object)number : default(Unit), value);
            Assert.True(parity.HasCompiledRoot);
            Assert.Empty(parity.Differences);
        }
        finally
        {
            context.Unload();
        }
    }

    private static void AssertUnnameableArgument(RunResult run, string innerCall)
    {
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM206", diagnostic.Id);
        Assert.Contains(
            $"cannot infer the type arguments for '{innerCall}'",
            diagnostic.GetMessage(),
            StringComparison.Ordinal);
        Assert.Equal(
            innerCall,
            diagnostic
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(diagnostic.Location.SourceSpan));
        run.EmitReference();
    }

    private static async Task AssertParityAsync<T>(RunResult producer, RunResult consumer, T expected)
    {
        var context = new AssemblyLoadContext("ImportedFactoryParity", isCollectible: true);
        try
        {
            Load(context, producer);
            var assembly = Load(context, consumer);
            var root = assembly.GetType("Application.Report", throwOnError: true)!;
            var instance = Activator.CreateInstance(root)!;
            var stepContext = StepRuntime.Default.CreateContext(
                cancellationToken: TestContext.Current.CancellationToken);
            var authored =
                (IStep<T>)
                    root.GetMethod("Execute", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(instance, null)!;
            var authoredResult = await TestExecutor.ExecuteAsync(
                authored,
                stepContext.Services,
                stepContext.CancellationToken);
            Assert.True(authoredResult.IsOk);
            Assert.Equal(expected, authoredResult.Value);
            var compare = typeof(ImportedWrapperGenerationTests).GetMethod(
                nameof(CompareAsync),
                BindingFlags.NonPublic | BindingFlags.Static)!;
            var (value, parity) = await (Task<(object, PlanParityReport)>)
                compare.MakeGenericMethod(root, typeof(T)).Invoke(null, [stepContext])!;
            Assert.Equal(expected, Assert.IsType<T>(value));
            Assert.True(parity.HasCompiledRoot);
            Assert.Empty(parity.Differences);
        }
        finally
        {
            context.Unload();
        }
    }

    private static async Task<(object, PlanParityReport)> CompareAsync<TRoot, TValue>(StepContext context)
        where TRoot : IStep<TValue>, new()
    {
        var result = await TestExecutor.ExecuteAsync(new TRoot(), context.Services, context.CancellationToken);
        Assert.True(result.IsOk);
        var plan =
            (Plan<TRoot, TValue>)
                typeof(TRoot).GetProperty("Plan", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        var parity = await PlanParity.CompareAsync(plan, () => new(new TRoot(), context));
        return (result.Value!, parity);
    }

    private static Assembly Load(AssemblyLoadContext context, RunResult run)
    {
        using var stream = new MemoryStream();
        var emit = run.Output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(emit.Diagnostics.Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        Assert.True(emit.Success);
        stream.Position = 0;
        return context.LoadFromStream(stream);
    }

    private static RunResult CreateProducer(string name = "Wrappers")
        => new CompilationTest(
            $$"""
            using System.Threading.Tasks;
            using Foam;

            namespace {{name}};

            [StepContract([])]
            public sealed record Guarded<T>(IStep<T> Body) : IStep<T>
            {
                private static readonly Plan<Guarded<T>, T> s_plan = new(
                    PlanNode.LeafAsync<Guarded<T>, T>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<T> IStep<T>.Plan => s_plan;

                private ValueTask<Result<T>> Execute(StepContext context) => Body.RunAsync(context);
            }

            [StepContract([])]
            public sealed record Pair<T>(IStep<T> Body, IStep<T> Other) : IStep<T>
            {
                private static readonly Plan<Pair<T>, T> s_plan = new(
                    PlanNode.LeafAsync<Pair<T>, T>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<T> IStep<T>.Plan => s_plan;

                {{(name == "W3"
                    ? "private async ValueTask<Result<T>> Execute(StepContext context)"
                        + " { var result = await Body.RunAsync(context); await Other.RunAsync(context); return result; }"
                    : "private ValueTask<Result<T>> Execute(StepContext context) => Body.RunAsync(context);")}}
            }

            [StepContract([])]
            public sealed record LabeledPair<T>(IStep<T> Body, object Label, IStep<T> Other) : IStep<T>
            {
                private static readonly Plan<LabeledPair<T>, T> s_plan = new(
                    PlanNode.LeafAsync<LabeledPair<T>, T>(
                        static (ref step, context) =>
                            (step.Label is IStep<int> ? step.Body : step.Other).RunAsync(context),
                        CallContract.Empty,
                        []));

                IPlan<T> IStep<T>.Plan => s_plan;
            }

            [StepContract([])]
            public sealed record FixedPair(IStep<int> Body, IStep<int> Other) : IStep<int>
            {
                private static readonly Plan<FixedPair, int> s_plan = new(
                    PlanNode.LeafAsync<FixedPair, int>(
                        static (ref step, context) => step.Body.RunAsync(context),
                        CallContract.Empty,
                        []));

                IPlan<int> IStep<int>.Plan => s_plan;
            }

            [StepContract([])]
            public readonly record struct Pick<T>(IStep<T> Primary, IStep<T> Label) : IStep<T>
            {
                private static readonly Plan<Pick<T>, T> s_plan = new(
                    PlanNode.LeafAsync<Pick<T>, T>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<T> IStep<T>.Plan => s_plan;

                private ValueTask<Result<T>> Execute(StepContext context) => Primary.RunAsync(context);
            }

            [StepContract([])]
            public readonly record struct PickLast<T>(IStep<T> Primary, IStep<T> Label) : IStep<T>
            {
                private static readonly Plan<PickLast<T>, T> s_plan = new(
                    PlanNode.LeafAsync<PickLast<T>, T>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<T> IStep<T>.Plan => s_plan;

                private ValueTask<Result<T>> Execute(StepContext context) => Label.RunAsync(context);
            }

            [StepContract([])]
            public sealed record Map<T, TOut>(IStep<T> Body, System.Func<T, TOut> Selector) : IStep<TOut>
            {
                private static readonly Plan<Map<T, TOut>, TOut> s_plan = new(
                    PlanNode.LeafAsync<Map<T, TOut>, TOut>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<TOut> IStep<TOut>.Plan => s_plan;

                private async ValueTask<Result<TOut>> Execute(StepContext context)
                {
                    var result = await Body.RunAsync(context);
                    return Flow.Ok(Selector(result.Value!));
                }
            }

            [StepContract([])]
            public sealed record ReferenceMap<T, TOut>(IStep<T> Body, System.Func<T, TOut> Selector) : IStep<TOut>
                where T : notnull where TOut : notnull
            {
                private static readonly Plan<ReferenceMap<T, TOut>, TOut> s_plan = new(
                    PlanNode.LeafAsync<ReferenceMap<T, TOut>, TOut>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<TOut> IStep<TOut>.Plan => s_plan;

                private async ValueTask<Result<TOut>> Execute(StepContext context)
                    => Flow.Ok(Selector((await Body.RunAsync(context)).Value!));
            }

            [StepContract([])]
            public sealed record Constrained<T>(IStep<T> Body) : IStep<T> where T : struct
            {
                private static readonly Plan<Constrained<T>, T> s_plan = new(
                    PlanNode.LeafAsync<Constrained<T>, T>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<T> IStep<T>.Plan => s_plan;

                private ValueTask<Result<T>> Execute(StepContext context) => Body.RunAsync(context);
            }

            [StepContract([])]
            public sealed record Erred<T, TError>(IStep<T, TError> Body) : IStep<T>
            {
                private static readonly Plan<Erred<T, TError>, T> s_plan = new(
                    PlanNode.LeafAsync<Erred<T, TError>, T>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<T> IStep<T>.Plan => s_plan;

                private ValueTask<Result<T>> Execute(StepContext context) => Body.RunAsync(context);
            }

            [StepContract([])]
            public sealed record Closed<T>(IStep<T, Never> Body) : IStep<T>
            {
                private static readonly Plan<Closed<T>, T> s_plan = new(
                    PlanNode.LeafAsync<Closed<T>, T>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<T> IStep<T>.Plan => s_plan;

                private ValueTask<Result<T>> Execute(StepContext context) => Body.RunAsync(context);
            }

            [StepContract([])]
            public sealed record Zip<T, U, R>(IStep<T> Body, IStep<U> Other, System.Func<T, U, R> Select) : IStep<R>
            {
                private static readonly Plan<Zip<T, U, R>, R> s_plan = new(
                    PlanNode.LeafAsync<Zip<T, U, R>, R>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<R> IStep<R>.Plan => s_plan;

                private async ValueTask<Result<R>> Execute(StepContext context)
                    => Flow.Ok(Select((await Body.RunAsync(context)).Value!, (await Other.RunAsync(context)).Value!));
            }

            [StepContract([])]
            public sealed record ClassClosed<T>(IStep<T, Never> Body) : IStep<T> where T : class
            {
                private static readonly Plan<ClassClosed<T>, T> s_plan = new(
                    PlanNode.LeafAsync<ClassClosed<T>, T>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<T> IStep<T>.Plan => s_plan;

                private ValueTask<Result<T>> Execute(StepContext context) => Body.RunAsync(context);
            }

            public static class Outer<T>
            {
                [StepContract([])]
                public sealed record InnerOpen(IStep<T> Body) : IStep<T>
                {
                    private static readonly Plan<InnerOpen, T> s_plan = new(
                        PlanNode.LeafAsync<InnerOpen, T>(
                            static (ref step, context) => step.Execute(context),
                            CallContract.Empty,
                            []));

                    IPlan<T> IStep<T>.Plan => s_plan;

                    private ValueTask<Result<T>> Execute(StepContext context) => Body.RunAsync(context);
                }

                [StepContract([])]
                public sealed record PairInner(IStep<T> Body, IStep<T> Other) : IStep<T>
                {
                    private static readonly Plan<PairInner, T> s_plan = new(
                        PlanNode.LeafAsync<PairInner, T>(
                            static (ref step, context) => step.Execute(context),
                            CallContract.Empty,
                            []));

                    IPlan<T> IStep<T>.Plan => s_plan;

                    private ValueTask<Result<T>> Execute(StepContext context) => Body.RunAsync(context);
                }
            }

            public static class Holder
            {
                [StepContract([])]
                public sealed record Nested(IStep<int> Body) : IStep<int>
                {
                    private static readonly Plan<Nested, int> s_plan = new(
                        PlanNode.LeafAsync<Nested, int>(
                            static (ref step, context) => step.Execute(context),
                            CallContract.Empty,
                            []));

                    IPlan<int> IStep<int>.Plan => s_plan;

                    private ValueTask<Result<int>> Execute(StepContext context) => Body.RunAsync(context);
                }

                [StepContract([])]
                public sealed record NestedGeneric<T>(IStep<T> Body) : IStep<T>
                {
                    private static readonly Plan<NestedGeneric<T>, T> s_plan = new(
                        PlanNode.LeafAsync<NestedGeneric<T>, T>(
                            static (ref step, context) => step.Execute(context),
                            CallContract.Empty,
                            []));

                    IPlan<T> IStep<T>.Plan => s_plan;

                    private ValueTask<Result<T>> Execute(StepContext context) => Body.RunAsync(context);
                }
            }

            public static class StepExtensions
            {
                [StepFactory]
                public static Pair<T> Pair<T>(this IStep<T> body, IStep<T> other) => new(body, other);

                [StepFactory]
                public static Holder.Nested Nested(this IStep<int> body) => new(body);

                [StepFactory]
                public static Holder.NestedGeneric<T> NestedGeneric<T>(this IStep<T> body) => new(body);
            }

            public static class Steps
            {
                [StepFactory]
                public static Pair<T> Pair<T>(IStep<T> body, IStep<T> other) => new(body, other);

                [StepFactory]
                public static LabeledPair<T> LabeledPair<T>(IStep<T> body, object label, IStep<T> other)
                    => new(body, label, other);

                [StepFactory]
                public static FixedPair FixedPair(IStep<int> body, IStep<int> other) => new(body, other);

                [StepFactory]
                public static Pick<T> Pick<T>(IStep<T> primary, IStep<T> label) => new(primary, label);

                [StepFactory]
                public static PickLast<T> PickLast<T>(IStep<T> primary, IStep<T> label) => new(primary, label);

                [StepFactory]
                public static Map<T, TOut> Map<T, TOut>(IStep<T> body, System.Func<T, TOut> selector) => new(body, selector);

                [StepFactory]
                public static ReferenceMap<T, TOut> MapSwapped<TOut, T>(IStep<T> body, System.Func<T, TOut> selector)
                    where T : notnull where TOut : notnull => new(body, selector);

                [StepFactory]
                public static Guarded<T> Guarded<T>(IStep<T> body) => new(body);

                [StepFactory]
                public static Outer<T>.InnerOpen InnerOpen<T>(IStep<T> body) => new(body);

                [StepFactory]
                public static Outer<T>.PairInner PairInner<T>(IStep<T> body, IStep<T> other) => new(body, other);

                [StepFactory]
                public static Zip<T, U, R> Zip<T, U, R>(IStep<T> body, IStep<U> other, System.Func<T, U, R> select) => new(body, other, select);

                [StepFactory]
                public static Guarded<T> GuardedTagged<T, TTag>(IStep<T> body, TTag tag) => new(body);

                [StepFactory]
                public static Erred<T, TError> Erred<T, TError>(IStep<T, TError> body) => new(body);

                [StepFactory]
                public static Closed<T> Closed<T>(IStep<T, Never> body) => new(body);

                [StepFactory]
                public static ClassClosed<T> ClassClosed<T>(IStep<T, Never> body) where T : class => new(body);

                [StepFactory]
                public static Constrained<T> Constrained<T>(IStep<T> body) where T : struct => new(body);

                [StepFactory]
                public static Holder.Nested Nested(IStep<int> body) => new(body);

                [StepFactory]
                public static Holder.NestedGeneric<T> NestedGeneric<T>(IStep<T> body) => new(body);
            }
            """,
            name).Run();
}
