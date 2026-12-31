using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Tests;

public sealed class PlanNodeEmissionTests
{
    private static readonly CSharpParseOptions s_parse = new(LanguageVersion.CSharp15);

    [Fact]
    public async Task Emit_Should_BindAuthoredNames_When_TheRecordUsesStaticImportsAliasesAndMembers()
    {
        // arrange
        const string source = """
            using Foam;
            using static Foam.Flow;
            using static App.SExtensions;
            using Number = System.Int32;
            namespace App;
            public static partial class S
            {
                [Step] public readonly partial record struct Read(int Id)
                {
                    private Result<int> Execute() => Ok(Id);
                }
            }
            [Step] public sealed partial record Pipeline(int Id)
            {
                private int Member => Id + 1;
                private Number Adjust(int input) => input + Member;
                private IStep<int> Execute() => Read(Member).Then(input => Read(Adjust(input)));
            }
            """;
        var compilation = new CompilationTest(source).Compilation;

        // act
        var assembly = Compile(compilation, out var plan);
        var result = await Run(assembly, "App.Pipeline", 10);

        // assert
        Assert.Contains("__FoamSharedPlan", plan, StringComparison.Ordinal);
        Assert.Contains("Read(Adjust(input))", plan, StringComparison.Ordinal);
        Assert.Contains("using Number = System.Int32;", plan, StringComparison.Ordinal);
        Assert.Equal(22, result.Value);
    }

    [Theory]
    [InlineData("Load(Id).Then(a => Load(a.Id).Then(a => Load(a.Id)))", 4)]
    [InlineData(
        """
            Load(Id).Then(a => Load(a.Id).Then(@a =>
                from marker in Load(10)
                from item in Load(10 * a.Id + marker.Id)
                select item))
            """,
        42)]
    [InlineData("Load(Id).Then(a => Reject(a.Id).OrElse(failure => failure switch { Missing missing => Load(missing.Id), _ => failure }))", 13)]
    public async Task Generate_Should_ReadTheInnermostParameter_When_ANestedLambdaReusesAName(
        string expression,
        int expected)
    {
        // arrange
        var source = $$"""
            using Foam;
            using static Foam.Flow;
            using static App.SExtensions;
            namespace App;
            public sealed record Item(int Id);
            public sealed record Missing(int Id);
            public static partial class S
            {
                [Step] public readonly partial record struct Load(int Id)
                {
                    private Result<Item> Execute() => Ok(new Item(Id + 1));
                }
                [Step] public readonly partial record struct Reject(int Id)
                {
                    private Result<Item> Execute() => Error(new Missing(Id + 10));
                }
            }
            [Step] public readonly partial record struct Pipeline(int Id)
            {
                private IStep<int> Execute() => ({{expression}}).Map(item => item.Id);
            }
            """;
        var compilation = new CompilationTest(source).Compilation;

        // act
        var assembly = Compile(compilation, out var plan);
        var result = await Run(assembly, "App.Pipeline", 1);

        // assert
        Assert.Equal(expected, result.Value);
        var cancellationToken = TestContext.Current.CancellationToken;
        var nodes = CSharpSyntaxTree
            .ParseText(plan, cancellationToken: cancellationToken)
            .GetRoot(cancellationToken)
            .DescendantNodes()
            .OfType<VariableDeclaratorSyntax>()
            .Where(variable => variable.Initializer?.Value is InvocationExpressionSyntax)
            .Select(variable =>
                (Name: variable.Identifier.ValueText, Factory: (InvocationExpressionSyntax)variable.Initializer!.Value)
            )
            .ToArray();
        var shadowed = nodes
            .Where(node =>
                node.Factory.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Parameter" }
                && node.Factory.ArgumentList.Arguments[0].Expression is LiteralExpressionSyntax { Token.ValueText: "a" or "missing" }
            )
            .ToArray();
        Assert.Equal(2, shadowed.Length);
        var reads = nodes
            .Where(node =>
                node.Factory.Expression
                    is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Call" or "CallAsync" }
            )
            .SelectMany(node => node.Factory.ArgumentList.Arguments)
            .Last(argument => argument.NameColon?.Name.Identifier.ValueText == "parametersRead");
        var readSlots = Assert.IsType<CollectionExpressionSyntax>(reads.Expression).Elements;
        if (expression.Contains(".OrElse(", StringComparison.Ordinal))
        {
            // The switch captures its arm value before the call; the final call reads the captured step.
            Assert.Contains("Load(missing.Id)", plan, StringComparison.Ordinal);
            Assert.Contains(readSlots, slot => slot.ToString().StartsWith("__FoamPlanHolder.Variable___prepared", StringComparison.Ordinal));
        }
        else
        {
            Assert.Contains(readSlots, slot => slot.ToString() == "__FoamPlanHolder." + shadowed[1].Name);
        }
        Assert.DoesNotContain(readSlots, slot => slot.ToString() == "__FoamPlanHolder." + shadowed[0].Name);
    }

    [Fact]
    public async Task Emit_Should_BindImplicitThis_When_TheCompositionIsARecordStruct()
    {
        // arrange
        const string source = """
            using Foam;
            using static Foam.Flow;
            namespace App
            {
                using Number = System.Int32;
                [Step] public readonly partial record struct Pipeline(int Id)
                {
                    private Number Adjust() => Id + 1;
                    private IStep<int> Execute() => Ok((Number)Adjust());
                }
            }
            """;
        var compilation = new CompilationTest(source).Compilation;

        // act
        var assembly = Compile(compilation, out var plan);
        var result = await Run(assembly, "App.Pipeline", 10);

        // assert
        Assert.Contains("__FoamSharedPlan", plan, StringComparison.Ordinal);
        Assert.Equal(11, result.Value);
    }

    [Fact]
    public async Task Emit_Should_ShowTheAuthoredLineAndNamedHelper_When_ARecoveryExpressionThrows()
    {
        // arrange
        const string source = """
            using Foam;
            using static Foam.Flow;
            namespace App;
            public sealed record Missing;
            [Step] public sealed partial record Load(int Id)
            {
                private Result<int> Execute() => Error(new Missing());
            }
            [Step] public sealed partial record Pipeline(int Id)
            {
                private IStep<int> Execute() => new Load(Id).OrElse(failure => failure switch { Missing => Ok(Id == 7 ? throw new System.InvalidOperationException("from the expression") : Id), _ => failure });
            }
            """;
        var compilation = new CompilationTest(source).Compilation;

        // act
        var assembly = Compile(compilation, out var plan);
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => Run(assembly, "App.Pipeline", 7));

        // assert
        Assert.Contains("__FoamSharedPlan", plan, StringComparison.Ordinal);
        var first = new StackTrace(exception, fNeedFileInfo: true).GetFrame(0)!;
        Assert.EndsWith("Steps.cs", first.GetFileName(), StringComparison.Ordinal);
        Assert.Equal(11, first.GetFileLineNumber());
        Assert.Equal("Execute_Ok_Int32", first.GetMethod()!.Name);
        Assert.DoesNotContain("<>c", exception.StackTrace, StringComparison.Ordinal);
        Assert.DoesNotContain("StepRuntime", exception.StackTrace, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("OrElse", "Ok(1)", "Execute_Switch")]
    [InlineData("MapError", "new Denied()", "Execute_MapError")]
    public async Task Emit_Should_ShowTheAuthoredSwitchLine_When_NoErrorArmMatches(string operation, string arm, string helper)
    {
        // arrange
        var source = $$"""
            using Foam;
            using static Foam.Flow;
            namespace App;
            public sealed record Missing;
            public sealed record Denied;
            [Step] public sealed partial record Load(int Id)
            {
                private Result<int> Execute() => Id == 0 ? Error(new Missing()) : Error(new Denied());
            }
            #pragma warning disable
            [Step] public sealed partial record Pipeline(int Id)
            {
                private IStep<int> Execute() => new Load(Id).{{operation}}(error =>
                    error switch { Missing => {{arm}}, _ when Id < 0 => {{arm}} });
            }
            """;
        var compilation = new CompilationTest(source).Compilation;
        var expectedLine = Array.FindIndex(source.Split('\n'), static line => line.TrimStart().StartsWith("error switch", StringComparison.Ordinal)) + 1;

        // act
        var assembly = Compile(compilation, out _);
        var exception = await Assert.ThrowsAsync<SwitchExpressionException>(() => Run(assembly, "App.Pipeline", 1));

        // assert
        var first = new StackTrace(exception, fNeedFileInfo: true).GetFrame(0)!;
        Assert.EndsWith("Steps.cs", first.GetFileName(), StringComparison.Ordinal);
        Assert.Equal(expectedLine, first.GetFileLineNumber());
        Assert.Equal(helper, first.GetMethod()!.Name);
        Assert.Equal("Denied", exception.UnmatchedValue!.GetType().Name);
    }

    [Theory]
    [InlineData("{ var value = Id + 1; return Ok(value); }", "statements before return")]
    [InlineData("=> Make();", "step-returning helper")]
    [InlineData("=> Id > 0 ? Make() : Ok(0);", "step-returning helper")]
    public void Emit_Should_ReportAnError_When_TheExpressionCannotBeLifted(string body, string reason)
    {
        // arrange
        var source = $$"""
            using Foam;
            using static Foam.Flow;
            namespace App;
            [Step] public sealed partial record Pipeline(int Id)
            {
                private IStep<int> Make() => Ok(Id + 2);
                private IStep<int> Execute() {{body}}
            }
            """;
        var compilation = new CompilationTest(source).Compilation;

        // act
        var result = Generate(compilation, out _);

        // assert
        var diagnostic = Assert.Single(
            result.Diagnostics,
            item => item.Properties.ContainsKey("foam.planNodeRejection"));
        Assert.Equal(reason == "statements before return" ? "FOAM211" : "FOAM212", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains(WellKnownDiagnosticTags.NotConfigurable, diagnostic.Descriptor.CustomTags);
        Assert.Equal("App.Pipeline", diagnostic.Properties["foam.composition"]);
        Assert.Equal(reason, diagnostic.Properties["foam.planNodeRejection"]);
        Assert.Contains(
            reason == "step-returning helper"
                ? "result of helper 'Make'"
                : "Found 'var value = Id + 1;' before 'Ok(value)'.",
            diagnostic.GetMessage(),
            StringComparison.Ordinal);
        Assert.Contains(diagnostic.Descriptor.HelpLinkUri, diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.DoesNotContain(
            result.GeneratedSources,
            item => item.HintName.StartsWith("Foam.PlanNodes.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("=>\n#pragma warning disable\nOk(1);", "FOAM217", "#pragma warning disable")]
    [InlineData("=> Ok(1)\n#if DEBUG\n#endif\n;", "FOAM217", "#if DEBUG")]
    [InlineData("=> Ok(1).Then(value => );", "FOAM217", ")")]
    [InlineData("{ var value = Id; var next = value + 1; return Ok(next); }", "FOAM211", "var value = Id;")]
    [InlineData("{ return Ok(1); return Ok(2); }", "FOAM211", "return Ok(1);")]
    [InlineData("{ }", "FOAM211", "{ }")]
    public void Emit_Should_PointAtTheObstacle_When_TheMethodCannotBeCopied(string body, string id, string located)
    {
        // arrange
        var source = $$"""
            using Foam;
            using static Foam.Flow;
            namespace App;
            [Step] public sealed partial record Pipeline(int Id)
            {
                private IStep<int> Execute() {{body}}
            }
            """;

        // act
        var run = new CompilationTest(source).Run(allowAuthoredErrors: true);

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics, item => item.Id == id);
        var span = diagnostic.Location.SourceSpan;
        Assert.Equal(located, source.Substring(span.Start, span.Length));
    }

    [Fact]
    public void Emit_Should_ReportTheCutBody_When_AnActiveDirectiveHoldsTheExpression()
    {
        // arrange
        const string header =
            "using Foam;\n[Step] public sealed partial record Pipeline { private IStep<int> Execute()";
        const string source = header + "\n#if X\n    => Flow.Ok(1);\n#endif\n}";
        var test = new CompilationTest(source);
        test.SetParseOptions("Steps.cs", s_parse.WithPreprocessorSymbols("X"));

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM217", diagnostic.Id);
        Assert.Contains("'Pipeline.Execute' does not have a liftable body.", diagnostic.GetMessage());
        Assert.Equal(new TextSpan(header.Length, 0), diagnostic.Location.SourceSpan);
    }

    // Only a type argument that Foam names itself can lose a nullable annotation. The copies of other calls keep their
    // warnings.
    [Theory]
    [InlineData("enable", "Same(value)", "((Same(value)))!")]
    [InlineData("enable", "S.Same(value)", "((S.Same(value)))!")]
    [InlineData("disable", "Same(value)", "Same(value)")]
    [InlineData("disable warnings", "Same(value)", "Same(value)")]
    [InlineData("enable", "Same<int>(value)", "Same<int>(value)")]
    [InlineData("enable", "S.Same<int>(value)", "S.Same<int>(value)")]
    [InlineData("enable", "new S.Same<int>(value)", "new S.Same<int>(value)")]
    [InlineData("enable", "new Whole(value)", "new Whole(value)")]
    public void Emit_Should_SuppressTheWarningOfTheCopy_When_TheCallInfersItsTypeArgument(
        string nullable,
        string call,
        string copy)
    {
        // arrange
        var source = $$"""
            #nullable {{nullable}}
            using Foam;
            using static App.SExtensions;
            using Whole = App.S.Same<int>;
            namespace App;
            public static partial class S
            {
                [Step] public sealed partial record Same<T>(T Value)
                {
                    private T Execute() => Value;
                }
            }
            [Step] public sealed partial record Pipeline(int[] Items)
            {
                private IStep<int> Execute() => Flow.ForEach(Items, value => {{call}}).Map(values => values.Length);
            }
            """;

        // act
        Compile(new CompilationTest(source).Compilation, out var plan);

        // assert
        Assert.Contains($"return {copy};", plan, StringComparison.Ordinal);
    }

    // The type argument of a wrapper is the value of its child, so an argument without a type cannot contradict it.
    [Theory]
    [InlineData("Keep(Same<int>(value), value)")]
    [InlineData("Same<int>(value).Keep(value)")]
    public async Task Emit_Should_TakeTheValueOfTheChild_When_AWrapperHasAnUntypedArgument(string call)
    {
        // arrange
        var source = $$"""
            using Foam;
            using static App.SExtensions;
            namespace App;
            public static partial class S
            {
                [Step] public sealed partial record Same<T>(T Value)
                {
                    private T Execute() => Value;
                }
                [Step] public sealed partial record Keep<T>(IStep<T> Child, T Other)
                {
                    private IStep<T> Execute() => Child.Map(value => value);
                }
                [Step] public sealed partial record Owner<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Child.Then(kept => Same(1).Then(value => {{call}}).Map(_ => kept));
                }
            }
            [Step] public sealed partial record Pipeline(int Id)
            {
                private IStep<int> Execute() => Same(Id).Owner();
            }
            """;

        // act
        var assembly = Compile(new CompilationTest(source).Compilation, out _);
        var result = await Run(assembly, "App.Pipeline", 10);

        // assert
        Assert.Equal(10, result.Value);
    }

    [Fact]
    public void Emit_Should_RejectThePlan_When_ACallHasABindingError()
    {
        // arrange
        const string source = """
            using Foam;
            namespace App;
            [Step] public sealed partial record Read(int Value)
            {
                private Result<int> Execute() => Flow.Ok(Value);
            }
            [Step] public sealed partial record Pipeline
            {
                private IStep<int> Execute() => new Read(1) { Value = 42 };
            }
            """;
        var compilation = new CompilationTest(source).Compilation;

        // act
        var result = Generate(compilation, out _);

        // assert
        var rejected = Assert.Single(result.Diagnostics);
        Assert.Equal(("FOAM215", DiagnosticSeverity.Error), (rejected.Id, rejected.Severity));
        Assert.DoesNotContain(
            result.GeneratedSources,
            source => source.HintName.StartsWith("Foam.PlanNodes.", StringComparison.Ordinal));
    }

    [Fact]
    public void Emit_Should_RejectAnEarlyFailure_When_TheGuardPrecedesTheFinalReturn()
    {
        // arrange
        const string source = """
            using Foam;
            using static Foam.Flow;
            namespace App;
            public sealed record Invalid;
            [Step] public sealed partial record Pipeline(int Id)
            {
                private IStep<int> Execute()
                {
                    if (Id < 0) return (Result<int>)Error(new Invalid());
                    return Ok(Id);
                }
            }
            """;
        var compilation = new CompilationTest(source).Compilation;

        // act
        var result = Generate(compilation, out _);

        // assert
        var diagnostic = Assert.Single(
            result.Diagnostics,
            item => item.Properties.ContainsKey("foam.planNodeRejection"));
        Assert.Equal("statements before return", diagnostic.Properties["foam.planNodeRejection"]);
        Assert.Equal("Steps.cs", diagnostic.Location.GetLineSpan().Path);
        Assert.StartsWith(
            "if (Id < 0)",
            compilation
                .SyntaxTrees.Single()
                .GetText(TestContext.Current.CancellationToken)
                .ToString(diagnostic.Location.SourceSpan),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Emit_Should_LocateTheAuthoredStatement_When_TheMethodUsesAMappedPath()
    {
        // arrange
        const string source = """
            using Foam;
            namespace App;
            [Step] public sealed partial record Pipeline(int Id)
            {
            #line 100 "Authored.cs"
                private IStep<int> Execute()
                {
                    var value = Id + 1;
                    return Flow.Ok(value);
                }
            #line default
            }
            """;
        var compilation = new CompilationTest(source).Compilation;

        // act
        var result = Generate(compilation, out _);

        // assert
        var diagnostic = Assert.Single(result.Diagnostics, issue => issue.Id == "FOAM211");
        Assert.Same(compilation.SyntaxTrees.Single(), diagnostic.Location.SourceTree);
        var location = diagnostic.Location.GetMappedLineSpan();
        Assert.Equal("Authored.cs", location.Path);
        Assert.Equal(102, location.StartLinePosition.Line + 1);
    }

    [Fact]
    public async Task Emit_Should_UseAnOpaqueCall_When_TheStepIsHandwritten()
    {
        // arrange
        const string source = """
            using Foam;
            using static Foam.Flow;
            using System.Threading.Tasks;
            namespace App;
            public sealed record Manual(int Id) : IStep<int>
            {
                private static readonly Plan<Manual, int> s_plan = new(
                    PlanNode.LeafAsync<Manual, int>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<int> IStep<int>.Plan => s_plan;

                private ValueTask<Result<int>> Execute(StepContext context) => new(Ok(Id));
            }
            [Step] public sealed partial record Pipeline(int Id)
            {
                private IStep<int> Execute() => new Manual(Id);
            }
            """;
        var compilation = new CompilationTest(source).Compilation;

        // act
        var assembly = Compile(compilation, out var plan);
        var result = await Run(assembly, "App.Pipeline", 7);

        // assert
        Assert.Contains("PlanNode.CallAsync<", plan, StringComparison.Ordinal);
        Assert.DoesNotContain("PlanNode.Invoke", plan, StringComparison.Ordinal);
        Assert.Equal(7, result.Value);
    }

    [Theory]
    [InlineData("S.Read(Id).Then(value => S.Read(value + 3))", "PlanNode.Then(", 10)]
    [InlineData("S.Read(Id).Do(value => S.Check(value))", "PlanNode.Do(", 7)]
    [InlineData("Id == 7 ? S.Read(Id) : S.Read(0)", "PlanNode.Conditional(", 7)]
    [InlineData("Id switch { 7 => S.Read(10), _ => S.Read(0) }", "PlanNode.Switch(", 10)]
    [InlineData("Using(Ok(Id), value => Ok(value + 3), value => S.Check(value))", "PlanNode.Using(", 10)]
    [InlineData("Using(Ok(new Lease(Id)), lease => Ok(lease.Id))", "PlanNode.Using(", 7)]
    [InlineData("Provide(S.ReadLease(), new Lease(Id))", "PlanNode.Provide(", 7)]
    [InlineData("Provide(resource: new Lease(Id), child: S.ReadLease())", "PlanNode.Provide(", 7)]
    [InlineData("Flow.When(false, S.Check(Id)).Then(S.Read(Id))", "PlanNode.Conditional(", 7)]
    [InlineData("from first in S.Read(Id) from second in S.Read(first + 3) select first", "PlanNode.Map(", 7)]
    [InlineData("new Inner(Id)", "static () => global::App.Inner.__FoamSharedPlan", 7)]
    [InlineData("Provided", "PlanNode.CallAsync<", 7)]
    public async Task Emit_Should_UseTheMatchingNode_When_TheCompositionUsesAFunctionalConstruct(
        string expression,
        string factory,
        int expected)
    {
        // arrange
        var source = $$"""
            using System;
            using Foam;
            using static Foam.Flow;
            namespace App;
            public sealed record Lease(int Id) : IDisposable { public void Dispose() {} }
            public static partial class S
            {
                [Step] public readonly partial record struct Read(int Value)
                {
                    private Result<int> Execute() => Ok(Value);
                }
                [Step] public readonly partial record struct ReadLease
                {
                    private Result<int> Execute([Scoped] Lease lease) => Ok(lease.Id);
                }
                [Step] public readonly partial record struct Check(int Id)
                {
                    private Result<Unit> Execute() => Ok();
                }
            }
            [Step] public sealed partial record Inner(int Id)
            {
                private IStep<int> Execute() => S.Read(Id);
            }
            [Step] public sealed partial record Pipeline(int Id{{(
                expression == "Provided" ? ", IStep<int> Provided" : "")}})
            {
                private IStep<int> Execute() => {{expression}};
            }
            """;

        // act
        var assembly = Compile(new CompilationTest(source).Compilation, out var plan);
        var result = await Run(assembly, "App.Pipeline", expression == "Provided" ? [7, Flow.Ok(7)] : [7]);

        // assert
        Assert.Contains(factory, plan, StringComparison.Ordinal);
        Assert.DoesNotContain("__FoamNodeState", plan, StringComparison.Ordinal);
        Assert.Equal(expected, result.Value);
    }

    [Theory]
    [InlineData("Read(Id).Then(Read(Id + 3))", "PlanNode.Then(", 10, "build 7,build 10,read 7,read 10")]
    [InlineData("Read(Id).Do(Read(Id + 3))", "PlanNode.Do(", 7, "build 7,build 10,read 7,read 10")]
    [InlineData("S.Reject().OrElse(Read(Id + 3))", "PlanNode.OrElse(", 10, "build 10,read 10")]
    [InlineData("Read(Id).Finally(Check(Id + 3))", "PlanNode.Finally(", 7, "build 7,build 10,read 7,check 10")]
    public async Task Emit_Should_ConstructEagerOperandsBeforeEitherRuns_When_TheCompositionJoinsTwoSteps(
        string expression,
        string factory,
        int expected,
        string calls)
    {
        // arrange
        var source = $$"""
            using System.Collections.Generic;
            using Foam;
            using static Foam.Flow;
            namespace App;
            public sealed record Conflict;
            public static partial class S
            {
                [Step] public readonly partial record struct Fetch(List<string> Events, int Id)
                {
                    private Result<int> Execute() { Events.Add($"read {Id}"); return Ok(Id); }
                }
                [Step] public readonly partial record struct Inspect(List<string> Events, int Id)
                {
                    private Result<Unit> Execute() { Events.Add($"check {Id}"); return Ok(); }
                }
                [Step] public readonly partial record struct Reject
                {
                    private Result<int> Execute() => Error(new Conflict());
                }
            }
            [Step] public sealed partial record Pipeline(int Id, List<string> Events)
            {
                private int Build(int value) { Events.Add($"build {value}"); return value; }
                private IStep<int> Execute() => {{expression.Replace("Read(Id)", "S.Fetch(Events, Build(Id))")
                    .Replace("Read(Id + 3)", "S.Fetch(Events, Build(Id + 3))")
                    .Replace("Check(Id + 3)", "S.Inspect(Events, Build(Id + 3))")}};
            }
            """;
        var events = new List<string>();

        // act
        var assembly = Compile(new CompilationTest(source).Compilation, out var plan);
        var result = await Run(assembly, "App.Pipeline", 7, events);

        // assert
        Assert.Contains(factory, plan, StringComparison.Ordinal);
        Assert.Equal(expected, result.Value);
        Assert.Equal(calls.Split(','), events);
    }

    [Fact]
    public async Task Emit_Should_KeepTheChildVisible_When_TheWrapperHasACompositionPlan()
    {
        // arrange
        const string source = """
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;
            namespace App;
            [Step] public readonly partial record struct Read(List<string> Events, int Id)
            {
                private Result<int> Execute() { Events.Add("child"); return Ok(Id); }
            }
            [Step] public sealed partial record Twice(IStep<int> Next, List<string> Events)
            {
                private IStep<int> Execute() => Next.Map(value => value * 2);
            }
            [Step] public sealed partial record Pipeline(int Id, List<string> Events)
            {
                private int BuildChild() { Events.Add("build child"); return Id; }
                private List<string> BuildWrapper() { Events.Add("build wrapper"); return Events; }
                private IStep<int> Execute() => new Twice(new Read(Events, BuildChild()), BuildWrapper());
            }
            """;
        var events = new List<string>();

        // act
        var assembly = Compile(new CompilationTest(source).Compilation, out var plan);
        var result = await Run(assembly, "App.Pipeline", 7, events);

        // assert
        Assert.Contains("PlanNode.Invoke(", plan, StringComparison.Ordinal);
        Assert.Equal(14, result.Value);
        Assert.Equal(["build child", "build wrapper", "child"], events);
    }

    [Fact]
    public async Task Emit_Should_ComputeTheFailurePayload_When_TheErrorReadsAnEarlierValue()
    {
        // arrange
        const string source = """
            using Foam;
            using static Foam.Flow;
            namespace App;
            public sealed record Conflict(int Id);
            [Step] public sealed partial record Pipeline(int Id)
            {
                private IStep<int> Execute() => Ok(Id).Then(value => value < 0 ? Ok(value) : Error(new Conflict(value)));
            }
            """;

        // act
        var assembly = Compile(new CompilationTest(source).Compilation, out var plan);
        var result = await Run(assembly, "App.Pipeline", 7);

        // assert
        Assert.Contains("PlanNode.Fail<", plan, StringComparison.Ordinal);
        Assert.Equal("App.Conflict", result.Error.Type.FullName);
        Assert.Equal(7, result.Error.Type.GetProperty("Id")!.GetValue(result.Error.Value));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Emit_Should_UseTheGeneratedFactory_When_AnOuterHelperBindsBeforeGeneration(bool grouped)
    {
        // arrange
        var factory = grouped ? "S" : "Steps";
        var test = CreateShadowedFactory(grouped, $"{factory}.Load(Id)");
        var input = test.Compilation;
        var token = TestContext.Current.CancellationToken;
        var call = input
            .SyntaxTrees.Single(tree => tree.FilePath == "Read.cs")
            .GetRoot(token)
            .DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Single();
        Assert.Equal(
            "Alpha",
            input.GetSemanticModel(call.SyntaxTree).GetSymbolInfo(call, token).Symbol!.ContainingNamespace.ToString());

        // act
        var run = Generate(input, out var output);

        // assert
        Assert.Empty(run.Diagnostics);
        Assert.Equal(
            "Alpha.App",
            output.GetSemanticModel(call.SyntaxTree).GetSymbolInfo(call, token).Symbol!.ContainingNamespace.ToString());
        var plan = run.GeneratedSources.Single(file => file.HintName == "Foam.PlanNodes.Alpha.App.Read.0.g.cs");
        var step = grouped ? "Alpha.App.S.Load" : "Alpha.App.Load";
        Assert.Contains("global::" + step, plan.SourceText.ToString(), StringComparison.Ordinal);
        var assembly = Load(output, new AssemblyLoadContext("Shadowed factory", isCollectible: true));
        var result = await Run(assembly, "Alpha.App.Read", 7);
        Assert.False(result.IsOk);
        Assert.Equal("Alpha.App.Deleted", result.Error.Type.FullName);
    }

    [Fact]
    public void Emit_Should_ReportTheHelper_When_TheGeneratedFactoryDoesNotAcceptTheArgument()
    {
        // arrange
        var test = CreateShadowedFactory(grouped: true, "S.Load((long)Id)", helperParameter: "long");

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.Result.Diagnostics);
        Assert.Equal("FOAM212", issue.Id);
        Assert.Contains("Compose the helper's steps directly", issue.GetMessage(), StringComparison.Ordinal);
    }

    private static CompilationTest CreateShadowedFactory(bool grouped, string body, string helperParameter = "int")
    {
        const string leaf = """
            [Step] public partial record Load(int Id)
            {
                private Result<int> Execute() => Flow.Error(new Deleted());
            }
            """;
        var helper = $"public static IStep<int> Load({helperParameter} id) => Flow.Ok((int)id);";
        var test = new CompilationTest(
            $$"""
            using Foam;
            namespace Alpha.App;
            public record Deleted;
            {{(grouped ? "public static partial class S { " + leaf + " }" : leaf)}}
            """);
        test.Add(
            $$"""
            using Foam;
            namespace Alpha;
            {{(
                grouped
                    ? "public static class Outer { extension(App.S) { " + helper + " } }"
                    : "public static class Steps { " + helper + " }")}}
            """,
            "Outer.cs");
        test.Add(
            $$"""
            using Foam;
            namespace Alpha.App
            {
                [Step] public partial record Read(int Id)
                {
                    private IStep<int> Execute() => {{body}};
                }
            }
            """,
            "Read.cs");
        return test;
    }

    [Theory]
    [InlineData("Id > 0 ? Ok(Id + 1) : Ok(0)", IncrementalStepRunReason.Cached)]
    [InlineData("Make()", IncrementalStepRunReason.Modified)]
    public void Emit_Should_OnlyInvalidateDependentOutput_When_ACompositionChanges(
        string changed,
        IncrementalStepRunReason callerReason)
    {
        // arrange
        const string callee = """
            using Foam;
            using static Foam.Flow;
            namespace App;
            [Step] public sealed partial record Inner(int Id)
            {
                private IStep<int> Make() => Ok(Id);
                private IStep<int> Execute() => Id > 0 ? Ok(Id) : Ok(0);
            }
            """;
        var fixture = new CompilationTest(
            """
            using Foam;
            namespace App;
            [Step] public sealed partial record Caller(int Id)
            {
                private IStep<int> Execute() => new Inner(Id);
            }
            [Step] public sealed partial record Independent(int Id)
            {
                private IStep<int> Execute() => Flow.Ok(Id);
            }
            """);
        fixture.Add(callee, "Callee.cs");
        var token = TestContext.Current.CancellationToken;
        var driver = CSharpGeneratorDriver.Create(
            [new FoamGenerator().AsSourceGenerator()],
            parseOptions: s_parse,
            driverOptions: new GeneratorDriverOptions(
                IncrementalGeneratorOutputKind.Implementation,
                trackIncrementalGeneratorSteps: true));
        var initial = driver.RunGenerators(fixture.Compilation, token);
        fixture.Replace(
            "Callee.cs",
            callee.Replace(
                "Execute() => Id > 0 ? Ok(Id) : Ok(0)",
                "Execute() => " + changed,
                StringComparison.Ordinal));

        // act
        var run = initial.RunGenerators(fixture.Compilation, token).GetRunResult().Results.Single();

        // assert
        Assert.Null(run.Exception);
        var drafts = run
            .TrackedSteps.Where(step => step.Key.EndsWith(".PlanNodeDraft", StringComparison.Ordinal))
            .SelectMany(step => step.Value.SelectMany(value => value.Outputs))
            .ToArray();
        Assert.Equal(2, drafts.Count(item => item.Reason == IncrementalStepRunReason.Cached));
        var verdicts = run.TrackedSteps["Foam.PlanNodeVerdict"].SelectMany(step => step.Outputs).ToArray();
        Assert.Equal(3, verdicts.Length);
        Assert.Equal(
            callerReason == IncrementalStepRunReason.Cached ? 1 : 2,
            verdicts.Count(item => item.Reason == IncrementalStepRunReason.Modified));
        var independent = run.GeneratedSources.Single(file => file.HintName == "Foam.PlanNodes.App.Independent.0.g.cs");
        Assert.Same(
            initial
                .GetRunResult()
                .Results.Single()
                .GeneratedSources.Single(file => file.HintName == independent.HintName)
                .SourceText,
            independent.SourceText);
        if (callerReason == IncrementalStepRunReason.Modified)
        {
            var diagnostic = Assert.Single(run.Diagnostics);
            Assert.Equal("FOAM212", diagnostic.Id);
            Assert.Equal("App.Inner", diagnostic.Properties["foam.composition"]);
            Assert.DoesNotContain(run.GeneratedSources, file => file.HintName == "Foam.PlanNodes.App.Caller.0.g.cs");
        }
    }

    [Fact]
    public void Emit_Should_ReferenceTheSameConstructionNode_When_AWrapperBindsItsChild()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            namespace App;
            [Step] public sealed partial record Wrap(IStep<int> Child)
            {
                private IStep<int> Execute() => Child.Map(static value => value);
            }
            [Step] public sealed partial record Caller
            {
                private IStep<int> Execute() => new Wrap(Flow.Ok(1));
            }
            """);

        // act
        var result = Generate(test.Compilation, out _);

        // assert
        var plan = result.GeneratedSources.Single(file => file.HintName == "Foam.PlanNodes.App.Caller.0.g.cs");
        var root = plan.SyntaxTree.GetRoot(TestContext.Current.CancellationToken);
        var nodes = root.DescendantNodes()
            .OfType<VariableDeclaratorSyntax>()
            .Where(static node => node.Initializer?.Value is InvocationExpressionSyntax)
            .ToArray();
        var call = Assert.Single(
            nodes,
            static node =>
                InvocationOf(node).Expression
                    is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "CallWithChildArgument" });
        var capture = Assert.Single(
            nodes,
            node =>
                InvocationOf(node).Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Then" }
                && InvocationOf(node)
                    .ArgumentList.Arguments[1]
                    .DescendantNodes()
                    .OfType<IdentifierNameSyntax>()
                    .Any(name => name.Identifier.ValueText == call.Identifier.ValueText));
        Assert.Equal(
            InvocationOf(capture).ArgumentList.Arguments[0].Expression.ToString(),
            InvocationOf(call).ArgumentList.Arguments[4].Expression.ToString());

        static InvocationExpressionSyntax InvocationOf(VariableDeclaratorSyntax node)
            => (InvocationExpressionSyntax)node.Initializer!.Value;
    }

    [Fact]
    public void Generate_Should_DeclareOnlyThePositionalChildDispatch_When_AParameterShadowsTheChildName()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            namespace App;
            [Step] public sealed partial record Wrap(IStep<IStep<int>> Child)
            {
                private IStep<int> Execute() => this.Child.Then(Child => Child);
            }
            """);

        // act
        var result = Generate(test.Compilation, out var output);

        // assert
        Assert.Empty(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        Assert.Empty(
            output
                .GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        var plan = Assert.Single(result.GeneratedSources, file => file.HintName == "Foam.PlanNodes.App.Wrap.0.g.cs");
        var calls = plan
            .SourceText.ToString()
            .Split('\n')
            .Where(static line => line.Contains("PlanNode.CallAsync<", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(2, calls.Length);
        Assert.Contains("contract: null", calls[1], StringComparison.Ordinal);
        Assert.Contains("contract: new() { DispatchedChildInput = 0 }", calls[0], StringComparison.Ordinal);
    }

    private static Assembly Compile(CSharpCompilation compilation, out string plan)
    {
        var result = Generate(compilation, out var output);
        Assert.Empty(
            result.Diagnostics.Where(diagnostic =>
                diagnostic.Severity >= DiagnosticSeverity.Warning && diagnostic.Id is not ("FOAM208" or "FOAM304")
            ));
        plan = result
            .GeneratedSources.Single(item => item.HintName == "Foam.PlanNodes.App.Pipeline.0.g.cs")
            .SourceText.ToString();
        return Load(output, new AssemblyLoadContext("Test composition", isCollectible: true));
    }

    private static GeneratorRunResult Generate(CSharpCompilation compilation, out Compilation output)
    {
        var token = TestContext.Current.CancellationToken;
        var driver = CSharpGeneratorDriver.Create(
            [new FoamGenerator().AsSourceGenerator()],
            parseOptions: s_parse,
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.Implementation));
        driver = (CSharpGeneratorDriver)driver.RunGeneratorsAndUpdateCompilation(compilation, out output, out _, token);
        var result = driver.GetRunResult().Results.Single();
        Assert.Null(result.Exception);
        return result;
    }

    private static async Task<Result<int>> Run(Assembly assembly, string typeName, params object[] arguments)
    {
        var type = assembly.GetType(typeName, throwOnError: true)!;
        var instance = (IStep<int>)Activator.CreateInstance(type, arguments)!;
        return await TestExecutor.ExecuteAsync(instance, cancellationToken: TestContext.Current.CancellationToken);
    }

    private static Assembly Load(Compilation compilation, AssemblyLoadContext context)
    {
        using var pe = new MemoryStream();
        using var pdb = new MemoryStream();
        var encoded = compilation
            .SyntaxTrees.Select(tree =>
                tree.Encoding is not null
                    ? tree
                    : tree.WithChangedText(SourceText.From(tree.GetText().ToString(), System.Text.Encoding.UTF8))
            )
            .ToArray();
        var result = compilation
            .RemoveAllSyntaxTrees()
            .AddSyntaxTrees(encoded)
            .Emit(
                pe,
                pdb,
                options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb),
                cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(result.Diagnostics.Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        pe.Position = 0;
        pdb.Position = 0;
        return context.LoadFromStream(pe, pdb);
    }
}
