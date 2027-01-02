using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public class HandwrittenStepContractTests
{
    [Theory]
    [InlineData("Intermediate", false)]
    [InlineData("Outer", false)]
    [InlineData("Intermediate", true)]
    public async Task Generate_Should_PublishOpenErrors_When_AStepWrapsAHandwrittenStep(string callee, bool detailed)
    {
        // arrange
        var producer = new CompilationTest(Producer(detailed), "Producer").Run();
        var call = $"Producer.S.{callee}()";
        var source = Consumer(detailed ? $"Provide({call}, \"scope\")" : call, message: true);
        var local = new CompilationTest(source, "Application", withMocha: true);
        local.Add(Producer(detailed), "Producer.cs");

        // act
        var importedRun = new CompilationTest(source, "Application", producer.EmitReference(), withMocha: true).Run();
        var localRun = local.Run();

        // assert
        var importedIssue = Assert.Single(await importedRun.AnalyzeAsync());
        var localIssue = Assert.Single(await localRun.AnalyzeAsync());
        Assert.Equal("FOAM601", importedIssue.Id);
        Assert.Equal(localIssue.Id, importedIssue.Id);
        Assert.Equal(localIssue.GetMessage(), importedIssue.GetMessage());
        Assert.Contains("Message 'Read'", importedIssue.GetMessage());
        Assert.Contains($"Handle every error of '{call}'", importedIssue.GetMessage());
        Assert.Null(importedRun.Output.GetTypeByMetadataName("Application.Read+Handler"));
        Assert.Null(localRun.Output.GetTypeByMetadataName("Application.Read+Handler"));

        AssertContract(producer, "Producer.S+Intermediate", open: true, detailed);
        AssertContract(producer, "Producer.S+Outer", open: true, detailed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_KeepAnOrdinaryCallerOpen_When_ItCallsAStepWithUnknownErrors(bool imported)
    {
        // arrange
        var source = Consumer("Producer.S.Intermediate()", message: false);
        var test = CreateConsumer(source, imported, withMocha: false);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        AssertContract(run, "Application.Read", open: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_CloseTheContract_When_AnOrdinaryCallerMapsEveryUnknownError(bool imported)
    {
        // arrange
        var source = Consumer(
            "Producer.S.Intermediate().MapError(_ => new InvalidOperationException())",
            message: false);
        var test = CreateConsumer(source, imported, withMocha: false);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        AssertContract(run, "Application.Read", open: false);
        var step = run.Output.GetTypeByMetadataName("Application.Read")!;
        Assert.Contains("typeof(global::System.InvalidOperationException)", GetContractSource(GetContract(step)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_EmitTheHandler_When_AMessageHandlesEveryUnknownError(bool imported)
    {
        // Guard: catch-all recovery still allows a message handler after the source starts publishing open errors.
        // arrange
        var source = Consumer("Producer.S.Intermediate().OrElse(_ => Ok(1))", message: true);
        var test = CreateConsumer(source, imported, withMocha: true);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        AssertContract(run, "Application.Read", open: false);
        Assert.NotNull(run.Output.GetTypeByMetadataName("Application.Read+Handler"));
    }

    [Fact]
    public async Task Generate_Should_KeepTheContractClosed_When_TheHandwrittenCallIsHandled()
    {
        // Guard: the handwritten call must not carry its original errors through a catch-all.
        // arrange
        var test = new CompilationTest(Producer());

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        AssertContract(run, "Producer.Handled", open: false);
        AssertContract(run, "Producer.S+ChildWrapper", open: true, child: true);
        var wrapper = run.Output.GetTypeByMetadataName("Producer.S+ChildWrapper")!;
        Assert.Equal(
            "global::Foam.StepContractAttribute(HasOpenErrors = true)",
            GetContractSource(GetContract(wrapper)));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Generate_Should_PublishTheSameOpenContract_When_AWrapperIsLocalOrImported(
        bool detailed,
        bool typedRecovery)
    {
        // arrange
        // The guarded discard satisfies C# exhaustiveness without closing Foam's unknown error set.
        var wrapperContinuation = typedRecovery
            ? "S.Intermediate().MapError(error => error switch { string => new Gone(), _ when true => new Gone() })"
            : "new Handwritten()";
        if (detailed)
        {
            wrapperContinuation += ".Then(_ => S.DependsOnService())";
        }

        var producerSource = Producer(wrapperContinuation: wrapperContinuation);
        var call = "Producer.S.ChildWrapper(Ok(1))";
        var source =
            Consumer(detailed ? $"Provide({call}, \"scope\")" : call, message: false)
            + "\n"
            + """
                [Step] public partial record Downstream
                {
                    private IStep<int> Execute() => new Read().OrElse(_ => Ok(2));
                }
                """;
        var producer = new CompilationTest(producerSource, "Producer").Run();
        var local = new CompilationTest(source, "Application");
        local.Add(producerSource, "Producer.cs");

        // act
        var localRun = local.Run();
        var importedRun = new CompilationTest(source, "Application", producer.EmitReference()).Run();

        // assert
        Assert.Empty(await producer.AnalyzeAsync());
        Assert.Empty(await localRun.AnalyzeAsync());
        Assert.Empty(await importedRun.AnalyzeAsync());
        localRun.AssertValid();
        importedRun.AssertValid();
        AssertContract(producer, "Producer.S+ChildWrapper", open: true, detailed, child: true);
        AssertContract(localRun, "Application.Read", open: true);
        AssertContract(importedRun, "Application.Read", open: true);
        var localRead = localRun.Output.GetTypeByMetadataName("Application.Read")!;
        var importedRead = importedRun.Output.GetTypeByMetadataName("Application.Read")!;
        Assert.Equal(GetContractSource(GetContract(localRead)), GetContractSource(GetContract(importedRead)));
        Assert.Equal(
            localRead.Interfaces.Select(i => i.ToDisplayString()),
            importedRead.Interfaces.Select(i => i.ToDisplayString()));
        AssertContract(localRun, "Application.Downstream", open: false);
        AssertContract(importedRun, "Application.Downstream", open: false);
    }

    [Fact]
    public async Task Generate_Should_PublishOpenErrors_When_AWrapperHasAnIncompleteTypedSwitch()
    {
        // arrange
        var test = new CompilationTest(
            Producer(wrapperContinuation: "S.Intermediate().MapError(error => error switch { string => new Gone() })"));

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM310", Assert.Single(await run.AnalyzeAsync()).Id);
        AssertContract(run, "Producer.S+ChildWrapper", open: true, child: true);
    }

    [Fact]
    public async Task Generate_Should_PublishTheCalleesOpenErrors_When_AWrapperBodyCallsAnOpenStep()
    {
        // arrange
        var source =
            Producer()
            + "\n"
            + """
                [Step] public partial record IndirectChildWrapper(IStep<int> Child)
                {
                    private IStep<int> Execute() => Child.Then(_ => S.Intermediate());
                }
                """;
        var test = new CompilationTest(source);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        AssertContract(run, "Producer.IndirectChildWrapper", open: true, child: true);
        var wrapper = run.Output.GetTypeByMetadataName("Producer.IndirectChildWrapper")!;
        Assert.Equal(
            "global::Foam.StepContractAttribute(HasOpenErrors = true)",
            GetContractSource(GetContract(wrapper)));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Generate_Should_ReportFOAM310_When_AnAlreadyOpenStepHasOnlyTypedRecoveryArms(
        bool imported,
        bool message)
    {
        // arrange
        var call = imported ? "new Producer.Opened()" : "Producer.S.Opened()";
        var source = $$"""
            #pragma warning disable CS8509
            using Foam;
            using Producer;
            {{(message ? "using Mocha.Mediator;" : "")}}

            namespace Application;

            public sealed record Gone;

            [Step] public partial record Read{{(message ? " : IQuery<Read.Result>" : "")}}
            {
                private IStep<int> Execute() => {{call}}
                    .MapError(error => error switch { Producer.Missing => new Gone() });
            }
            """;
        var reference = imported ? new CompilationTest(ImportedOpenProducer, "Producer").Run().EmitReference() : null;
        var test = new CompilationTest(source, "Application", reference, withMocha: message);
        if (!imported)
        {
            test.Add(LocalOpenProducer, "Producer.cs");
        }

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("FOAM310", diagnostic.Id);
        Assert.Contains($"'{call}' can fail with errors that Foam does not know.", diagnostic.GetMessage());
        Assert.DoesNotContain(
            run.Result.GeneratedSources,
            source => source.HintName == "Foam.PlanNodes.Application.Read.0.g.cs");
        Assert.Null(run.Output.GetTypeByMetadataName("Application.Read+Handler"));

        AssertContract(run, "Application.Read", open: true);
        var step = run.Output.GetTypeByMetadataName("Application.Read")!;
        var error = Assert.Single(Assert.Single(GetContract(step).ConstructorArguments).Values);
        Assert.Equal("Application.Gone", error.Value?.ToString());
        Assert.Contains(step.Interfaces, i => i.ToDisplayString() == "Foam.IStep<int>");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_PublishTheError_When_AReferencedHandwrittenStepDeclaresIt(bool sourceReference)
    {
        // arrange
        var reference = CreateHandwrittenReference("public", sourceReference);
        const string call = "new Producer.Handwritten(1)";
        var unhandled = new CompilationTest(Consumer(call, message: true), reference: reference, withMocha: true);
        var handled = new CompilationTest(
            Consumer($"{call}.OrElse(_ => Ok(2))", message: true),
            reference: reference,
            withMocha: true);

        // act
        var unhandledRun = unhandled.Run();
        var handledRun = handled.Run();
        unhandledRun.AssertValid();
        handledRun.AssertValid();
        var step = unhandledRun.Output.GetTypeByMetadataName("Application.Read")!;
        var declaredError = Assert.Single(Assert.Single(GetContract(step).ConstructorArguments).Values);

        // assert
        Assert.Empty(await unhandledRun.AnalyzeAsync());
        Assert.Equal("Producer.Declared", declaredError.Value?.ToString());
        Assert.NotNull(unhandledRun.Output.GetTypeByMetadataName("Application.Read+Handler"));
        Assert.Empty(await handledRun.AnalyzeAsync());
        Assert.NotNull(handledRun.Output.GetTypeByMetadataName("Application.Read+Handler"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_RequireTheMissingArm_When_AReferencedHandwrittenStepCanFail(bool sourceReference)
    {
        // arrange
        var reference = CreateHandwrittenReference("public", sourceReference);
        const string call = "new Producer.Handwritten(1)";
        var body = $"{call}.OrElse(error => error switch {{ InvalidOperationException => Ok(2) }})";
        var test = new CompilationTest(
            "#pragma warning disable CS8509\n" + Consumer(body, false),
            reference: reference);

        // act
        var issues = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal("FOAM310", Assert.Single(issues).Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Generate_Should_RejectConstruction_When_AReferencedHandwrittenErrorIsInaccessible(bool sourceReference)
    {
        // arrange
        var reference = CreateHandwrittenReference("internal", sourceReference);
        var test = new CompilationTest(Consumer("new Producer.Handwritten(1)", message: false), reference: reference);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM222", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Fact]
    public async Task Generate_Should_PublishOpenErrors_When_AWrappedHandwrittenStepHasAnUnusedContract()
    {
        // arrange
        var producer = new CompilationTest(
            """
            using System.Threading.Tasks;
            using Foam;

            namespace Producer;

            public sealed record Declared;

            [StepContract(typeof(Declared))]
            public sealed record Handwritten : IStep<int>
            {
                private static readonly Plan<Handwritten, int> s_plan = new(
                    PlanNode.LeafAsync<Handwritten, int>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<int> IStep<int>.Plan => s_plan;

                private ValueTask<Result<int>> Execute(StepContext context) => new(Flow.Error("unknown"));
            }

            public static partial class S
            {
                [Step] public partial record Intermediate
                {
                    private IStep<int> Execute() => new Handwritten();
                }
            }
            """,
            "Producer");
        var source = Consumer("Producer.S.Intermediate()", message: true);

        // act
        var producerRun = producer.Run();
        var consumerRun = new CompilationTest(
            source,
            "Application",
            producerRun.EmitReference(),
            withMocha: true).Run();

        // assert
        var warning = Assert.Single(await producerRun.AnalyzeAsync());
        Assert.Equal("FOAM224", warning.Id);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        AssertContract(producerRun, "Producer.S+Intermediate", open: true);
        var step = producerRun.Output.GetTypeByMetadataName("Producer.S+Intermediate")!;
        Assert.Empty(Assert.Single(GetContract(step).ConstructorArguments).Values);
        Assert.Equal("FOAM601", Assert.Single(await consumerRun.AnalyzeAsync()).Id);
        Assert.Null(consumerRun.Output.GetTypeByMetadataName("Application.Read+Handler"));
    }

    private const string LocalOpenProducer = """
        using Foam;
        using static Foam.Flow;

        namespace Producer;

        public sealed record Missing;

        public static partial class S
        {
            [Step] public partial record Broken
            {
                private Result<int> Execute() => Error(new Missing());
            }

            [Step] public partial record Opened
            {
                private IStep<int> Execute() => S.Broken().MapError(_ => (object)new Missing());
            }
        }
        """;

    private const string ImportedOpenProducer = """
        using System.Threading.Tasks;
        using Foam;

        namespace Producer;

        public sealed record Missing;

        [StepContract(HasOpenErrors = true)]
        public sealed record Opened : IStep<int>
        {
            private static readonly Plan<Opened, int> s_plan = new(
                PlanNode.LeafAsync<Opened, int>(
                    static (ref step, context) => step.Execute(context),
                    CallContract.Empty,
                    []));

            IPlan<int> IStep<int>.Plan => s_plan;

            private ValueTask<Result<int>> Execute(StepContext context) => new(Flow.Error(new Missing()));
        }
        """;

    private static MetadataReference CreateHandwrittenReference(string accessibility, bool sourceReference)
    {
        var library = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            namespace Producer;

            {{accessibility}} sealed record Declared;

            [StepContract(typeof(Declared))]
            public sealed record Handwritten(int Id) : IStep<int>
            {
                private static readonly Plan<Handwritten, int> s_plan = new(
                    PlanNode.LeafAsync<Handwritten, int>(
                        static (ref step, _) => new(step.Id == 0 ? Ok(0) : Error(new Declared())),
                        CallContract.Empty,
                        []));

                IPlan<int> IStep<int>.Plan => s_plan;
            }
            """,
            "Producer").Run();
        return sourceReference ? library.Output.ToMetadataReference() : library.EmitReference(metadataOnly: true);
    }

    private static void AssertContract(RunResult run, string name, bool open, bool detailed = false, bool child = false)
    {
        var step = run.Output.GetTypeByMetadataName(name)!;
        var contract = GetContract(step);
        var source = GetContractSource(contract);
        if (open)
        {
            Assert.Contains("HasOpenErrors = true", source);
        }
        else
        {
            Assert.DoesNotContain("HasOpenErrors", source);
        }

        Assert.Equal(detailed ? 5 : 1, contract.ConstructorArguments.Length);
        Assert.Equal(open, contract.NamedArguments.Any(a => a.Key == "HasOpenErrors" && a.Value.Value is true));
        Assert.Contains(step.Interfaces, i => i.Name == "IStep" && i.Arity == (open || child ? 1 : 2));
    }

    private static AttributeData GetContract(INamedTypeSymbol step)
        => Assert.Single(step.GetAttributes(), a => a.AttributeClass?.Name == "StepContractAttribute");

    private static string GetContractSource(AttributeData contract)
        => contract.ApplicationSyntaxReference!.GetSyntax(TestContext.Current.CancellationToken).ToString();

    private static CompilationTest CreateConsumer(string source, bool imported, bool withMocha)
    {
        if (imported)
        {
            var producer = new CompilationTest(Producer(), "Producer").Run();
            return new CompilationTest(source, "Application", producer.EmitReference(), withMocha: withMocha);
        }

        var test = new CompilationTest(source, "Application", withMocha: withMocha);
        test.Add(Producer(), "Producer.cs");
        return test;
    }

    private static string Producer(bool detailed = false, string wrapperContinuation = "new Handwritten()")
        => $$"""
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;

            namespace Producer;

            public sealed record Handwritten : IStep<int>
            {
                private static readonly Plan<Handwritten, int> s_plan = new(
                    PlanNode.LeafAsync<Handwritten, int>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<int> IStep<int>.Plan => s_plan;

                private ValueTask<Result<int>> Execute(StepContext context) => new(Error("unknown"));
            }

            public static partial class S
            {
                [Step] public partial record Intermediate
                {
                    private IStep<int> Execute() => {{(
                    detailed ? "new Handwritten().Then(_ => S.DependsOnService())" : "new Handwritten()")}};
                }

                [Step] public partial record DependsOnService
                {
                    private int Execute([Scoped] string value) => value.Length;
                }

                [Step] public partial record Outer
                {
                    private IStep<int> Execute() => S.Intermediate();
                }
            }

            [Step] public partial record Handled
            {
                private IStep<int> Execute() => new Handwritten().OrElse(_ => Ok(1));
            }

            public sealed record Gone;

            public static partial class S
            {
                [Step] public partial record ChildWrapper(IStep<int> Child)
                {
                    private IStep<int> Execute() => Child.Then(_ => {{wrapperContinuation}});
                }
            }
            """;

    private static string Consumer(string expression, bool message)
        => $$"""
            using System;
            using Foam;
            using Producer;
            using static Foam.Flow;
            {{(message ? "using Mocha.Mediator;" : "")}}

            namespace Application;

            [Step] public partial record Read{{(message ? " : IQuery<Read.Result>" : "")}}
            {
                private IStep<int> Execute() => {{expression}};
            }
            """;
}
