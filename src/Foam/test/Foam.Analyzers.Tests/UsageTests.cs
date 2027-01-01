using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Foam.Analyzers.Tests;

public class UsageTests
{
    [Fact]
    public async Task Analyze_Should_ReportTheConversion_When_AnHttpHandlerReturnsAResult()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using Microsoft.AspNetCore.Builder;

            namespace Example;

            [Step]
            internal sealed partial record Load(int Id)
            {
                private int Execute() => Id;
            }

            internal static class Handler
            {
                public static void Map(WebApplication app)
                    => app.MapGet("/product", Result<int> () => new Load(1));
            }
            """,
            withAspNetCore: true,
            withImplementationOutput: true);

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var issue = Assert.Single(issues, static item => item.Id == "FOAM205");
        var source = issue.Location.SourceTree!.GetText(TestContext.Current.CancellationToken);
        Assert.Equal("new Load(1)", source.ToString(issue.Location.SourceSpan));
    }

    [Theory]
    [InlineData("Factory", "S.Load().Execute()")]
    [InlineData("Constructor", "new S.Load().Execute()")]
    [InlineData("RunAsync", "await ((IStep<int>)S.Load()).RunAsync(context)")]
    [InlineData("InvokeAsync", "await context.InvokeAsync(S.Load())")]
    public async Task Analyze_Should_AllowDirectExecution_When_LeafMapsTheOutcome(string caseName, string call)
    {
        // arrange
        var signature = call.StartsWith("await", StringComparison.Ordinal)
            ? "async ValueTask<Result<int>>"
            : "Result<int>";
        var accessibility = caseName is "Factory" or "Constructor" ? "public" : "private";
        var test = new CompilationTest($$"""
            using Foam;
            using System.Threading.Tasks;
            using static Foam.Flow;
            public record Missing;
            public record Unavailable;
            public static partial class S
            {
                [Step] public partial record Load { {{accessibility}} Result<int> Execute() => Error(new Missing()); }
            }
            [Step] public partial record Read
            {
                private {{signature}} Execute(StepContext context)
                {
                    var result = {{call}};
                    return result.IsOk ? Ok(result.Value) : Error(new Unavailable());
                }
            }
            """);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal(accessibility == "public" ? ["FOAM209"] : [], issues.Select(issue => issue.Id));
        await run.GetSnapshot(caseName).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Execute", "S.Load().Execute().IsOk", "")]
    [InlineData("Observed", "S.Load().RunAsync(default(StepContext)).IsCompleted", "")]
    [InlineData("RunAsync", "((IStep<int>)S.Load()).RunAsync(default).IsCompleted", "")]
    [InlineData("InvokeAsync", "default(StepContext).InvokeAsync(S.Load()).IsCompleted", "")]
    [InlineData(
        "CallAsync",
        "default(StepContext).CallAsync<int, S.Load>(S.Load(), typeof(S.Load), 1).IsCompleted",
        "")]
    [InlineData("ConditionalRun", "Optional?.RunAsync(default).IsCompleted ?? false",
        "private IStep<int>? Optional => S.Load();")]
    [InlineData("ConditionalExecute", "Optional?.Execute().IsOk ?? false", "private S.Load? Optional => S.Load();")]
    public async Task Analyze_Should_RejectDirectExecution_When_CompositionHidesACall(
        string caseName,
        string call,
        string members)
    {
        // arrange
        var callsExecute = caseName is "Execute" or "ConditionalExecute";
        var test = Create($"Ok({call})", "bool", members, callsExecute ? "public" : "private");

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var operation = caseName is "Execute" or "ConditionalExecute" ? "Execute"
            : caseName is "InvokeAsync" or "CallAsync" ? caseName : "RunAsync";
        var issue = Assert.Single(issues, diagnostic => diagnostic.Id == "FOAM207");
        Assert.Equal(callsExecute ? ["FOAM209"] : [], issues.Where(d => d != issue).Select(d => d.Id));
        Assert.Contains(operation, issue.GetMessage(), StringComparison.Ordinal);
        await run.GetSnapshot(caseName, diagnostics: issues).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("S.Load().Execute().IsOk", "")]
    [InlineData("Optional?.Execute().IsOk ?? false", "private S.Load? Optional => S.Load();")]
    public async Task Analyze_Should_NotReportDirectExecution_When_ExecuteIsInaccessible(string call, string members)
    {
        var run = Create($"Ok({call})", "bool", members).Run();

        var compilerErrors = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.All(compilerErrors, diagnostic => Assert.Equal("CS0122", diagnostic.Id));
        Assert.NotEmpty(compilerErrors);
        Assert.DoesNotContain(await run.AnalyzeAsync(), diagnostic => diagnostic.Id is "FOAM207" or "FOAM209");
    }

    [Fact]
    public async Task Analyze_Should_RejectStepExecution_When_TheReceiverInheritsTheImplementation()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using System.Threading.Tasks;

            public class Base
            {
                public virtual ValueTask<Result<int>> RunAsync(StepContext context) => new(Flow.Ok(7));
                public bool RunAsync(int value) => value > 0;
            }

            public class Runner : Base, IStep<int>
            {
                private static readonly Plan<Runner, int> s_plan = new(
                    PlanNode.LeafAsync<Runner, int>(
                        static (ref step, context) => step.RunAsync(context),
                        CallContract.Empty,
                        []));

                IPlan<int> IStep<int>.Plan => s_plan;
            }

            public sealed class OverridingRunner : Runner
            {
                public override ValueTask<Result<int>> RunAsync(StepContext context) => new(Flow.Ok(13));
            }

            public sealed class HidingRunner : Runner
            {
                public new bool RunAsync(StepContext context) => true;
            }

            [Step]
            public partial record Read(
                Runner Inherited, Runner? Optional, OverridingRunner Overriding, HidingRunner Hiding, Base Plain)
            {
                private IStep<bool> Execute() => Flow.Ok(
                    Inherited.RunAsync(default(StepContext)).IsCompleted &&
                    Optional?.RunAsync(default(StepContext)).IsCompleted == true &&
                    Overriding.RunAsync(default(StepContext)).IsCompleted &&
                    Inherited.RunAsync(1) &&
                    Hiding.RunAsync(default(StepContext)) &&
                    Plain.RunAsync(default(StepContext)).IsCompleted);
            }
            """);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal(
            [("FOAM207", "Inherited.RunAsync"), ("FOAM207", ".RunAsync"),
                ("FOAM207", "Overriding.RunAsync")],
            issues.Select(issue => (issue.Id,
                issue.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                    .ToString(issue.Location.SourceSpan))));
        await run.GetSnapshot(diagnostics: issues).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Analyze_Should_IgnoreHelperCalls_When_OnlyTheLeafReturnDefinesTheContract()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using System.Threading.Tasks;
            [Step] public partial record Read
            {
                private Task<Result<int>> Execute()
                {
                    int Map() { return Ok(1); }
                    int Ok(int n) => n;
                    return Task.FromResult(Flow.Ok(Map()));
                }
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Unexecuted", "Flow.Ok<object>(new Load())", "FOAM205")]
    [InlineData("Shadowed", "Ok(1)", "FOAM206")]
    public async Task Analyze_Should_CheckTheReturnedOutcome_When_LeafUsesFromResult(
        string caseName, string outcome, string diagnostic)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            using System.Threading.Tasks;
            [Step] public partial record Load { private Result<int> Execute() => Flow.Ok(1); }
            [Step] public partial record Read(bool Active)
            {
                internal static Result<object> Ok(int value) => Flow.Ok<object>(value);
                private Task<Result<object>> Execute()
                    => Task.FromResult(Active ? {{outcome}} : Flow.Ok<object>(0));
            }
            """);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal(diagnostic, Assert.Single(issues).Id);
        await run.GetSnapshot(caseName, diagnostics: issues).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Foam")]
    [InlineData("Consumer")]
    public async Task Analyze_Should_IgnoreSender_When_OnlyTheRemovedMediatorNameMatches(string assemblyName)
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            [Step] public partial record Read(Mediator Sender)
            {
                private IStep<bool> Execute() => Flow.Ok(Sender.SendAsync().IsCompleted);
            }
            """, name: assemblyName);
        test.Add("""
            namespace Foam;
            public abstract class Mediator
            {
                public abstract System.Threading.Tasks.ValueTask SendAsync();
            }
            """, "MediatorContract.cs");

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(issues);
        await run.GetSnapshot(assemblyName, diagnostics: issues).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Ordinary", "Read.cs", "")]
    [InlineData("GeneratedFile", "Read.g.cs", "")]
    [InlineData("GeneratedAttribute", "Read.cs", "[System.CodeDom.Compiler.GeneratedCode(\"Fixture\", \"1\")] ")]
    public async Task Analyze_Should_CheckVisibleCalls_When_TheCompositionHasAnEmittedContract(
        string caseName,
        string fileName,
        string attribute)
    {
        // arrange
        const string call = "((IStep<int>?)new Load())?.RunAsync(default).IsCompleted ?? false";
        var test = new CompilationTest("""
            using Foam;
            [Step] public partial record Load { private Result<int> Execute() => Flow.Ok(7); }
            public static class Scalar
            {
                public static bool Ok(bool value) => value;
                public static bool Error(bool value) => value;
                public static bool MapError(bool value) => value;
            }
            """);
        string CreateSource(string expression)
            => $$"""
                #nullable enable
                using Foam;
                [Step] public partial record Read
                {
                    {{attribute}}private IStep<bool> Execute() => Flow.Ok(Scalar.Ok(Scalar.Error(Scalar.MapError(
                        {{expression}}))));
                }
                [Step] public partial record Leaf
                {
                    private Result<bool> Execute()
                        => Flow.Ok(((IStep<int>?)new Load())?.RunAsync(default).IsCompleted ?? false);
                }
                """;
        test.Add(CreateSource(call), fileName);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();
        var cancellationToken = TestContext.Current.CancellationToken;
        var tree = run.Input.SyntaxTrees.Single(tree => tree.FilePath == fileName);
        var model = run.Output.GetSemanticModel(tree);
        var records = tree.GetRoot(cancellationToken).DescendantNodes().OfType<RecordDeclarationSyntax>().ToArray();
        var composition = records.Single(static record => record.Identifier.ValueText == "Read");
        var leaf = records.Single(static record => record.Identifier.ValueText == "Leaf");
        var callSpan = composition.DescendantNodes().OfType<MemberBindingExpressionSyntax>()
            .Single(static member => member.Name.Identifier.ValueText == "RunAsync").Span;
        var document = await run.Output.WithAnalyzers(FoamAnalyzerSet.All)
            .GetAnalyzerSemanticDiagnosticsAsync(model, null, cancellationToken);
        var span = await run.Output.WithAnalyzers(FoamAnalyzerSet.All)
            .GetAnalyzerSemanticDiagnosticsAsync(model, callSpan, cancellationToken);
        var unrelated = await run.Output.WithAnalyzers(FoamAnalyzerSet.All)
            .GetAnalyzerSemanticDiagnosticsAsync(model, leaf.Span, cancellationToken);
        test.Replace(fileName, CreateSource("true"));
        var repaired = test.Run();
        var repairedTree = repaired.Input.SyntaxTrees.Single(tree => tree.FilePath == fileName);
        var repairedDocument = await repaired.Output.WithAnalyzers(FoamAnalyzerSet.All)
            .GetAnalyzerSemanticDiagnosticsAsync(repaired.Output.GetSemanticModel(repairedTree), null, cancellationToken);

        // assert
        run.AssertValid();
        repaired.AssertValid();
        IEnumerable<Diagnostic>[] scopes = [issues, document, span];
        Assert.All(scopes, scope =>
        {
            var issue = Assert.Single(scope);
            Assert.Equal(("FOAM207", tree, callSpan), (issue.Id, issue.Location.SourceTree, issue.Location.SourceSpan));
            Assert.Contains(".RunAsync(", issue.GetMessage(), StringComparison.Ordinal);
        });
        Assert.All<IEnumerable<Diagnostic>>([unrelated, repairedDocument, await repaired.AnalyzeAsync()],
            static scope => Assert.Empty(scope));
        await run.GetSnapshot(caseName, diagnostics: issues).MatchMarkdownAsync(cancellationToken);
    }

    [Theory]
    [InlineData("Scalar", "object?", "Flow.Ok<object?>(7 as object)", false)]
    [InlineData("Step", "object?", "Flow.Ok<object?>(new Load() as object)", true)]
    [InlineData("SuppressedStep", "object", "Flow.Ok((new Load() as object)!)", true)]
    public async Task Analyze_Should_RejectWidenedSteps_When_AnOutcomeUsesAnAsConversion(
        string caseName,
        string outcomeType,
        string outcome,
        bool isStep)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            [Step] public partial record Load { private Result<int> Execute() => Flow.Ok(7); }
            [Step] public partial record Composition
            {
                private IStep<{{outcomeType}}> Execute() => {{outcome}};
            }
            [Step] public partial record Leaf
            {
                private Result<{{outcomeType}}> Execute() => {{outcome}};
            }
            """);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        (string, string)[] expected = isStep ? [("FOAM205", "new Load()"), ("FOAM205", "new Load()")] : [];
        Assert.Equal(
            expected,
            issues.Select(issue =>
                (
                    issue.Id,
                    issue
                        .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                        .ToString(issue.Location.SourceSpan))
            ));
        await run.GetSnapshot(caseName, diagnostics: issues).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Analyze_Should_RejectConvertedStepValues_When_AnOutcomeOrMapUsesAnImplicitOperator()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;

            [Step]
            public sealed partial record Source(int Id)
            {
                public static implicit operator Source(int id) => new(id);
                private Result<int> Execute() => Flow.Ok(Id);
            }

            public sealed record Data(int Id)
            {
                public static implicit operator Data(int id) => new(id);
            }

            [Step]
            public sealed partial record Leaf(int Id)
            {
                private Result<Source> Execute() => Flow.Ok<Source>(Id);
            }

            [Step]
            public sealed partial record Composition(int Id)
            {
                private IStep<Source> Execute() => Flow.Ok<Source>(Id);
            }

            [Step]
            public sealed partial record Mapped(int Id)
            {
                private IStep<Source> Execute() => Flow.Ok(Id).Map<int, Source>(value => value);
            }

            [Step]
            public sealed partial record ScalarLeaf(int Id)
            {
                private Result<Data> Execute()
                {
                    Source source = Id;
                    return Flow.Ok<Data>(source.Id);
                }
            }

            [Step]
            public sealed partial record Empty
            {
                private IStep<Source?> Execute() => Flow.Ok<Source?>(null);
            }
            """);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal(
            [("FOAM205", "Id"), ("FOAM205", "Id"),
                ("FOAM205", "value")],
            issues.Select(issue => (issue.Id,
                issue.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                    .ToString(issue.Location.SourceSpan))));
        await run.GetSnapshot(diagnostics: issues).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("ImplicitStep", "implicit", "StepPayload", "Payload", "Id", "Id")]
    [InlineData("ExplicitStep", "explicit", "StepPayload", "object", "(Payload)Id", "(Payload)Id")]
    [InlineData("SuppressedStep", "implicit", "StepPayload", "Payload", "((this.Id!))", "this.Id")]
    [InlineData("ImplicitScalar", "implicit", "ScalarPayload", "Payload", "Id", null)]
    [InlineData("ExplicitScalar", "explicit", "ScalarPayload", "object", "(Fallback ?? (Payload)Id)!", null)]
    public async Task Analyze_Should_CheckTheOperatorReturnType_When_AnOutcomeWidensAConversion(
        string caseName,
        string operatorKind,
        string operatorReturnType,
        string outcomeType,
        string value,
        string? diagnosticSpan)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;

            [Step]
            public sealed partial record Composition(Scalar Id, object? Fallback)
            {
                private IStep<{{outcomeType}}> Execute() => Flow.Ok<{{outcomeType}}>({{value}});
            }
            """);
        test.Add($$"""
            using Foam;

            [Step]
            public sealed partial record Leaf(Scalar Id, object? Fallback)
            {
                private Result<{{outcomeType}}> Execute() => Flow.Ok<{{outcomeType}}>({{value}});
            }
            """, "Leaf.cs");
        test.Add($$"""
            public readonly struct Scalar
            {
                public static {{operatorKind}} operator {{operatorReturnType}}(Scalar value) => new();
            }
            """, "Scalar.cs");
        test.Add("public class Payload;", "Payload.cs");
        test.Add("public sealed class ScalarPayload : Payload;", "ScalarPayload.cs");
        test.Add("""
            using System.Threading.Tasks;
            using Foam;

            public sealed class StepPayload : Payload, IStep<int>
            {
                private static readonly Plan<StepPayload, int> s_plan = new(
                    PlanNode.LeafAsync<StepPayload, int>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<int> IStep<int>.Plan => s_plan;

                private ValueTask<Result<int>> Execute(StepContext context) => new(Flow.Ok(7));
            }
            """, "StepPayload.cs");

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        (string, string, string)[] expected = diagnosticSpan is null
            ? []
            : [("FOAM205", "Leaf.cs", diagnosticSpan), ("FOAM205", "Steps.cs", diagnosticSpan)];
        Assert.Equal(expected, issues.OrderBy(issue => issue.Location.SourceTree!.FilePath, StringComparer.Ordinal)
            .Select(issue => (issue.Id, issue.Location.SourceTree!.FilePath,
                issue.Location.SourceTree.GetText(TestContext.Current.CancellationToken)
                    .ToString(issue.Location.SourceSpan))));
        await run.GetSnapshot(caseName, diagnostics: issues).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Analyze_Should_AllowLiftedConversions_When_TheOperandIsEmpty()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using System.Threading.Tasks;

            public readonly struct Scalar
            {
                public static implicit operator StepPayload(Scalar value) => new();
            }

            public readonly struct OptionalScalar
            {
                public static implicit operator StepPayload?(OptionalScalar value) => new StepPayload();
            }

            public readonly struct StepPayload : IStep<int>
            {
                private static readonly Plan<StepPayload, int> s_plan = new(
                    PlanNode.LeafAsync<StepPayload, int>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<int> IStep<int>.Plan => s_plan;

                private ValueTask<Result<int>> Execute(StepContext context) => new(Flow.Ok(7));
            }

            [Step]
            public sealed partial record Composition
            {
                private IStep<(
                    StepPayload?, StepPayload?, StepPayload?, StepPayload?, StepPayload?, object?)> Execute() =>
                    from castNull in Flow.Ok<StepPayload?>((Scalar?)null)
                    from defaultValue in Flow.Ok<StepPayload?>(default(Scalar?))
                    from constructed in Flow.Ok<StepPayload?>(new Scalar?())
                    from nullableReturn in Flow.Ok<StepPayload?>(default(OptionalScalar?))
                    from explicitCast in Flow.Ok((StepPayload?)default(Scalar?))
                    from widened in Flow.Ok<object?>((StepPayload?)default(Scalar?))
                    select (castNull, defaultValue, constructed, nullableReturn, explicitCast, widened);
            }

            [Step]
            public sealed partial record Leaf(int Choice)
            {
                private Result<StepPayload?> Execute() => Choice switch
                {
                    0 => Flow.Ok<StepPayload?>((Scalar?)null),
                    1 => Flow.Ok<StepPayload?>(default(Scalar?)),
                    2 => Flow.Ok<StepPayload?>(new Scalar?()),
                    3 => Flow.Ok<StepPayload?>(default(OptionalScalar?)),
                    _ => Flow.Ok((StepPayload?)default(Scalar?))
                };
            }

            [Step]
            public sealed partial record WidenedLeaf
            {
                private Result<object?> Execute() => Flow.Ok<object?>((StepPayload?)default(Scalar?));
            }
            """);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(issues);
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Analyze_Should_AllowLiftedConversions_When_StandardConversionsPreserveEmptyOperands()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using System.Linq;
            using System.Threading.Tasks;

            public readonly struct StepPayload : IStep<int>
            {
                public static int OperatorCalls { get; private set; }

                public static implicit operator StepPayload(int value)
                {
                    OperatorCalls++;
                    return new();
                }

                private static readonly Plan<StepPayload, int> s_plan = new(
                    PlanNode.LeafAsync<StepPayload, int>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<int> IStep<int>.Plan => s_plan;

                private ValueTask<Result<int>> Execute(StepContext context) => new(Flow.Ok(7));
            }

            [Step]
            public sealed partial record Composition
            {
                private IStep<(StepPayload?, StepPayload?, StepPayload?, StepPayload?, StepPayload?)> Execute() =>
                    from castNull in Flow.Ok<StepPayload?>((short?)null)
                    from constructed in Flow.Ok<StepPayload?>(new short?())
                    from defaultValue in Flow.Ok<StepPayload?>(default(short?))
                    from widened in Flow.Ok<StepPayload?>((int?)(short?)null)
                    from explicitCast in Flow.Ok((StepPayload?)default(short?))
                    select (castNull, constructed, defaultValue, widened, explicitCast);
            }

            [Step]
            public sealed partial record Leaf(int Choice)
            {
                internal Result<StepPayload?> RunAuthored() => Execute();

                private Result<StepPayload?> Execute() => Choice switch
                {
                    0 => Flow.Ok<StepPayload?>((short?)null),
                    1 => Flow.Ok<StepPayload?>(new short?()),
                    2 => Flow.Ok<StepPayload?>(default(short?)),
                    3 => Flow.Ok<StepPayload?>((int?)(short?)null),
                    _ => Flow.Ok((StepPayload?)default(short?))
                };
            }

            public static class Probe
            {
                public static async Task<(bool, int, bool, int)> RunAsync()
                {
                    var leafEmpty = Enumerable.Range(0, 5).Select(choice => new Leaf(choice).RunAuthored()).ToArray()
                        .All(result => result.IsOk && result.Value is null);
                    var leafCalls = StepPayload.OperatorCalls;

                    IStep<(StepPayload?, StepPayload?, StepPayload?, StepPayload?, StepPayload?)> step =
                        new Composition();
                    var composition = await new StepExecutor().ExecuteAsync(step);
                    var compositionEmpty = composition.IsOk && composition.Value is (null, null, null, null, null);
                    return (leafEmpty, leafCalls, compositionEmpty, StepPayload.OperatorCalls - leafCalls);
                }
            }
            """);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();
        using var stream = new MemoryStream();
        var emit = run.Output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        run.AssertValid();
        Assert.Empty(issues);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
        var consumer = Assembly.Load(stream.ToArray());
        var probe = consumer.GetType("Probe")!.GetMethod("RunAsync")!
            .CreateDelegate<Func<Task<(bool, int, bool, int)>>>();
        Assert.Equal((true, 0, true, 0), await probe());
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Analyze_Should_ReportConvertedSteps_When_TheOperatorCanExecute()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using System.Threading.Tasks;

            public readonly struct Scalar
            {
                public static implicit operator StepPayload(Scalar value) => new();
            }

            public readonly struct OptionalScalar
            {
                public static implicit operator StepPayload?(OptionalScalar? value) => new StepPayload();
            }

            public readonly struct Intermediate
            {
                public static implicit operator int?(Intermediate? value) => 1;
            }

            public readonly struct StepPayload : IStep<int>
            {
                public static implicit operator StepPayload(int value) => new();
                public static implicit operator StepPayload?(string? value) => new StepPayload();

                private static readonly Plan<StepPayload, int> s_plan = new(
                    PlanNode.LeafAsync<StepPayload, int>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<int> IStep<int>.Plan => s_plan;

                private ValueTask<Result<int>> Execute(StepContext context) => new(Flow.Ok(7));
            }

            [Step]
            public sealed partial record Composition(Scalar Value, Scalar? Optional, short Id, short? OptionalId)
            {
                private IStep<(
                    StepPayload?, StepPayload?, StepPayload?, StepPayload?, StepPayload?,
                    StepPayload?, StepPayload?, StepPayload?, object?)> Execute() =>
                    from populated in Flow.Ok<StepPayload?>(new Scalar?(Value))
                    from unknown in Flow.Ok<StepPayload?>(Optional)
                    from reference in Flow.Ok<StepPayload?>((string?)null)
                    from required in Flow.Ok<StepPayload?>((StepPayload)default(Scalar?)!)
                    from nullable in Flow.Ok<StepPayload?>(default(OptionalScalar?))
                    from convertedValue in Flow.Ok<StepPayload?>((short?)Id)
                    from convertedUnknown in Flow.Ok<StepPayload?>(OptionalId)
                    from convertedByOperator in Flow.Ok<StepPayload?>((int?)default(Intermediate?))
                    from widened in Flow.Ok<object?>((StepPayload?)default(OptionalScalar?))
                    select (populated, unknown, reference, required, nullable,
                        convertedValue, convertedUnknown, convertedByOperator, widened);
            }

            [Step]
            public sealed partial record Leaf(int Choice, Scalar Value, Scalar? Optional, short Id, short? OptionalId)
            {
                private Result<StepPayload?> Execute() => Choice switch
                {
                    0 => Flow.Ok<StepPayload?>(new Scalar?(Value)),
                    1 => Flow.Ok<StepPayload?>(Optional),
                    2 => Flow.Ok<StepPayload?>((string?)null),
                    3 => Flow.Ok<StepPayload?>((StepPayload)default(Scalar?)!),
                    4 => Flow.Ok<StepPayload?>(default(OptionalScalar?)),
                    5 => Flow.Ok<StepPayload?>((short?)Id),
                    6 => Flow.Ok<StepPayload?>(OptionalId),
                    _ => Flow.Ok<StepPayload?>((int?)default(Intermediate?))
                };
            }

            [Step]
            public sealed partial record WidenedLeaf
            {
                private Result<object?> Execute() => Flow.Ok<object?>((StepPayload?)default(OptionalScalar?));
            }
            """);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var arguments = new[]
        {
            "new Scalar?(Value)", "Optional", "(string?)null", "(StepPayload)default(Scalar?)!",
            "default(OptionalScalar?)", "(short?)Id", "OptionalId", "(int?)default(Intermediate?)",
            "(StepPayload?)default(OptionalScalar?)"
        };
        Assert.Equal(arguments.Concat(arguments).Select(argument => ("FOAM205", argument)),
            issues.Select(issue => (issue.Id,
                issue.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                    .ToString(issue.Location.SourceSpan))));
        await run.GetSnapshot(diagnostics: issues).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Analyze_Should_AllowSuccessfulValues_When_NullIsSuppressedOrLeafWorkIsOpaque()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;

            [Step]
            public sealed partial record Composition
            {
                private IStep<Load?> Execute() => Flow.Ok<Load?>((null!));
            }
            """);
        test.Add("""
            using Foam;

            [Step]
            public sealed partial record Leaf(bool Empty)
            {
                private Result<object?> Execute() => Empty ? Flow.Ok<object?>((null!)) : Flow.Ok<object?>(Read());

                private static object Read() => new Load();
            }
            """, "Leaf.cs");
        test.Add("""
            using Foam;

            [Step]
            public sealed partial record Load
            {
                private Result<int> Execute() => Flow.Ok(7);
            }
            """, "Load.cs");

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(issues);
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Analyze_Should_RejectWidenedSteps_When_AnOutcomeUsesCoalescing()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;

            [Step]
            public partial record Load
            {
                private Result<int> Execute() => Flow.Ok(7);
            }

            [Step]
            public partial record Composition(Load? Optional, object? Fallback)
            {
                private IStep<object> Execute() => Flow.Ok(Optional ?? Fallback ?? new Load());
            }

            [Step]
            public partial record Leaf(bool Active, object? Fallback)
            {
                private Result<object> Execute() => Active
                    ? Flow.Ok(Fallback ?? 1)
                    : Flow.Ok(Fallback ?? new Load());
            }
            """);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal(
            [("FOAM205", "Optional"), ("FOAM205", "new Load()"), ("FOAM205", "new Load()")],
            issues.Select(issue =>
                (
                    issue.Id,
                    issue
                        .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                        .ToString(issue.Location.SourceSpan))
            ));
        await run.GetSnapshot(diagnostics: issues).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Authored", "Load()", true)]
    [InlineData("Qualified", "S.Load()", false)]
    public async Task Analyze_Should_RequireTheEmittedFactory_When_AnAttributedHelperShadowsIt(
        string caseName,
        string call,
        bool usesAuthoredHelper)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            using static SExtensions;
            public record Missing;
            public record Unavailable;
            public static partial class S
            {
                [Step] public partial record Load { private Result<int> Execute() => Flow.Error(new Missing()); }
            }
            [Step] public partial record Other { private Result<int> Execute() => Flow.Error(new Unavailable()); }
            [Step] public partial record Read
            {
                [StepFactory]
                private static Other Load() => new();

                private IStep<int> Execute() => {{call}};
            }
            """);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Equal(usesAuthoredHelper ? ["FOAM206"] : Array.Empty<string>(), issues.Select(static issue => issue.Id));
        await run.GetSnapshot(caseName, diagnostics: issues).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Let", "from x in Load() let ignored = Load() select x")]
    [InlineData("Map", "Load().Map(x => Load())")]
    [InlineData("Operator", "Load().Then(x => Ok<Load>(Load()))")]
    public async Task Analyze_Should_ReportUnexecutedStep_When_StepIsUsedAsData(string caseName, string plan)
    {
        // arrange
        var test = Create(plan, plan.Contains("let ", StringComparison.Ordinal) ? "int" : "Load");

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        Diagnostic? rejected = null;
        if (caseName == "Let")
        {
            rejected = Assert.Single(run.GeneratorDiagnostics, issue => issue.Id == "FOAM201");
            Assert.Equal("Read", rejected.Properties["foam.composition"]);
        }
        var issue = Assert.Single(issues, issue => issue != rejected);
        Assert.Equal("FOAM205", issue.Id);
        Assert.True(issue.Location.IsInSource);
        await run.GetSnapshot(caseName, diagnostics: issues).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("OneFrom", "from x in Load() select Load()")]
    [InlineData("TwoFroms", "from x in Load() from y in Load() select Load()")]
    [InlineData("Nested", "from x in Load() select (from y in Load() select Load())")]
    [InlineData("Chained", "from x in Load() select Load().Map(y => x + y)")]
    public async Task Analyze_Should_RunTheSelectedStep_When_SelectHoldsAStep(string caseName, string plan)
    {
        // arrange
        var test = Create(plan, "int");

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(issues);
        await run.GetSnapshot(caseName, diagnostics: issues).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Map", "Ok(id)")]
    [InlineData("select", "Ok(id)")]
    [InlineData("Map", "id == 1 ? Ok(id) : Error(new ProjectMissing(id))")]
    [InlineData("Map", "id switch { 1 => Ok(id), _ => Error(new ProjectMissing(id)) }")]
    [InlineData("Map", "id == 1 ? (Ok(id)) : (id == 2 ? Ok(2) : Error(new ProjectMissing(id)))")]
    public async Task Analyze_Should_SuggestContinuing_When_ProjectionReturnsAnInlineResult(string kind, string result)
    {
        // arrange
        var map = kind == "Map";
        var projection = map ? $"FindProject(Id).Map(id => {result})" : $"from id in FindProject(Id) select {result}";
        var continuation = map
            ? $"FindProject(Id).Then(id => {result})"
            : $"from id in FindProject(Id) from value in {result} select value";
        var advice = map
            ? "Use 'Then' instead of 'Map' to continue with the result."
            : "Use 'from' to continue with the result, then select its value.";

        // act
        var issues = await CreateResultProjection(projection, "Result<int>").Run().AnalyzeAsync();
        var corrected = CreateResultProjection(continuation, "int").Run();

        // assert
        corrected.AssertValid();
        Assert.Empty(await corrected.AnalyzeAsync());
        var issue = Assert.Single(issues, issue => issue.Id == "FOAM205");
        Assert.Equal(
            result,
            issue
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(issue.Location.SourceSpan));
        Assert.Equal(
            $"'{result}' creates an unexecuted step in 'PreviewProject'. '{kind}' treats the 'Foam.Result<int>' as data. "
                + advice
                + DiagnosticMessages.Docs("FOAM205"),
            issue.GetMessage());
        Assert.Equal("", issue.Properties["foam.fix"]);
    }

    [Theory]
    [InlineData("id == 1 ? Ok(id) : Error(new ProjectMissing(id))")]
    [InlineData("id switch { 1 => Ok(id), _ => Error(new ProjectMissing(id)) }")]
    [InlineData("id == 1 ? (Ok(id)) : (id == 2 ? Ok(2) : Error(new ProjectMissing(id)))")]
    public async Task Analyze_Should_AcceptValueAndFailure_When_SelectBranchesReturnAnInlineResult(string result)
    {
        // arrange
        var test = CreateResultProjection($"from id in FindProject(Id) select {result}", "int");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Fact]
    public async Task Analyze_Should_RejectDefault_When_SelectRunsAnInlineResultBranch()
    {
        // arrange
        var test = CreateResultProjection(
            "from id in FindProject(Id) select id switch { 1 => Ok(id), _ => default }",
            "int");

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM201", issue.Id);
        var text = run.Input.SyntaxTrees.Single().GetText(TestContext.Current.CancellationToken);
        Assert.Equal("default", text.ToString(issue.Location.SourceSpan));
    }

    [Theory]
    [InlineData("Map", "{ return Ok(id); }", "Ok(id)", "Result<int>", "Foam.Result<int>")]
    [InlineData("Map", "Error(new ProjectMissing(id))", "Error(new ProjectMissing(id))", "Failure", "Foam.Failure")]
    [InlineData("select", "Error(new ProjectMissing(id))", "Error(new ProjectMissing(id))", "Failure", "Foam.Failure")]
    [InlineData("Map", "Helpers.Ok(id)", "Helpers.Ok(id)", "Result<int>", "Foam.Result<int>")]
    [InlineData("select", "Helpers.Ok(id)", "Helpers.Ok(id)", "Result<int>", "Foam.Result<int>")]
    [InlineData("Map", "id == 1 ? Ok(id) : default", "id == 1 ? Ok(id) : default", "Result<int>", "Foam.Result<int>")]
    [InlineData("Map", "(object)Ok(id)", "Ok(id)", "object", "Foam.Result<int>")]
    [InlineData(
        "Map",
        "(id == 1 ? Ok(id) : Error(new ProjectMissing(id)))!",
        "id == 1 ? Ok(id) : Error(new ProjectMissing(id))",
        "Result<int>",
        "Foam.Result<int>")]
    public async Task Analyze_Should_KeepGenericAdvice_When_ProjectionCannotContinueWithAnInlineResult(
        string kind,
        string result,
        string span,
        string type,
        string reportedType)
    {
        // arrange
        var projection =
            kind == "Map" ? $"FindProject(Id).Map(id => {result})" : $"from id in FindProject(Id) select {result}";
        var test = CreateResultProjection(projection, type);

        // act
        var issues = await test.Run().AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues, issue => issue.Id == "FOAM205");
        Assert.Equal(
            span,
            issue
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(issue.Location.SourceSpan));
        Assert.Equal(
            $"'{span}' creates an unexecuted step in 'PreviewProject'. '{kind}' treats the '{reportedType}' as data. "
                + "Compose the step instead of returning it as data."
                + DiagnosticMessages.Docs("FOAM205"),
            issue.GetMessage());
        Assert.Equal("", issue.Properties["foam.fix"]);
    }

    [Fact]
    public async Task Analyze_Should_DetectAHiddenProjection_When_TheValueWasWidened()
    {
        // arrange
        var test = Create("Load().Map(x => x > 0 ? (object)Load() : x)", "object");

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Equal("FOAM205", Assert.Single(issues).Id);
        await run.GetSnapshot(diagnostics: issues).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Analyze_Should_KeepNormalBitwiseOperators_When_UsedInAProjection()
    {
        // arrange
        var test = Create("Load().Map(x => x | x >> 1)", "int");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("DoStep", "Load().Do(x => Load())", "x => Load()", "Load().Then(x => Load())")]
    [InlineData("DoValue", "Load().Do(x => Ok(1))", "x => Ok(1)", "Load().Then(x => Ok(1))")]
    public async Task Analyze_Should_WarnAboutDiscard_When_TheOperandProducesData(
        string caseName,
        string body,
        string operand,
        string fix)
    {
        // arrange
        var test = Create(body, "int");

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM208", issue.Id);
        Assert.Equal($"'{body}' discards a success value in 'Read'. '{operand}' returns 'int'. "
            + $"Pass that value to the rest of the composition: '{fix}'. "
            + "See https://chillicream.com/docs/foam/diagnostics/foam208 or docs/diagnostics/foam208.md in the Foam package.", issue.GetMessage());
        Assert.Equal("Read", issue.Properties["foam.step"]);
        var replacement = Assert.IsType<string>(issue.Properties["foam.fix"]);
        Assert.Equal(fix, replacement);
        Create(replacement, "int").Run().AssertValid();
        await run.GetSnapshot(caseName, diagnostics: [issue]).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Analyze_Should_ReportForeignSymbol_When_WhereBypassesAQueryCheck()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using static Foam.Flow;
            using static S;
            using static SExtensions;
            public static partial class S
            {
                [Step] public partial record Load
                {
                    private Result<int> Execute() => Ok(1);
                    public IStep<int> Where(System.Func<int, IStep<Unit>> predicate) => this;
                }
            }
            [Step] public partial record Read
            {
                private IStep<int> Execute() => from x in Load() where Ok() select x;
            }
            """);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal("FOAM206", Assert.Single(issues).Id);
        await run.GetSnapshot(diagnostics: issues).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Analyze_Should_ReportForeignSymbol_When_HelperShadowsAFactory()
    {
        // arrange
        var test = Create("Load()", "int", "internal static IStep<int> Load() => Ok(5);");

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Equal("FOAM201", Assert.Single(run.GeneratorDiagnostics).Id);
        Assert.Equal(["FOAM201", "FOAM206"], issues.Select(static issue => issue.Id));
        await run.GetSnapshot(diagnostics: issues).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    private static CompilationTest CreateResultProjection(string body, string type)
        => new(
            $$"""
            using Foam;
            using static Foam.Flow;
            using static S;
            using static SExtensions;

            public sealed record ProjectMissing(int Id);

            public static partial class S
            {
                [Step]
                public sealed partial record FindProject(int Id)
                {
                    private Result<int> Execute() => Id > 0 ? Ok(Id) : Error(new ProjectMissing(Id));
                }
            }

            public static class Helpers
            {
                public static Result<int> Ok(int id) => Flow.Ok(id);
            }

            [Step]
            public sealed partial record PreviewProject(int Id)
            {
                private IStep<{{type}}> Execute() => {{body}};
            }
            """);

    private static CompilationTest Create(string body, string type, string extra = "", string accessibility = "private")
        => new($$"""
            using Foam;
            using static Foam.Flow;
            using static S;
            using static SExtensions;

            public static partial class S
            {
                [Step]
                public readonly partial record struct Load
                {
                    {{accessibility}} Result<int> Execute() => Ok(1);
                }
            }

            [Step]
            public partial record Read
            {
                {{extra}}
                private IStep<{{type}}> Execute() => {{body}};
            }
            """);
}
