using CookieCrumble;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public class PlanDefinitionTests
{
    [Fact]
    public async Task Generate_Should_ExposeTheLeafDefinition_When_ReferencingOnlyMetadata()
    {
        // arrange
        var producer = new CompilationTest("""
            using Foam;

            namespace Package;

            public sealed record Missing;

            [Step]
            public readonly partial record struct Lookup(int Value, bool Exists)
            {
                private Result<int> Execute() => Exists ? Flow.Ok(Value) : Flow.Error(new Missing());
            }
            """, "Producer").Run();
        producer.AssertValid();
        var consumer = new CompilationTest("""
            using System.Threading.Tasks;
            using Foam;
            using Package;

            namespace Consumer;

            public static class Inspect
            {
                public static Plan<Lookup, int> Definition => Lookup.Plan;

                public static PlanNode Root => Definition.Root;

                public static ValueTask<Result<int>> InvokeAsync(Lookup lookup, StepContext context)
                    => context.Runtime.RunAsync(Definition, lookup, context);
            }
            """, reference: producer.EmitReference(metadataOnly: true));

        // act
        var run = consumer.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(diagnostics);
        await run.GetSnapshot(reference: producer, contractType: "Package.Lookup")
            .Add(producer.GetSource("Foam.Leaf.Package.Lookup"),
                "Referenced output · Foam.Leaf.Package.Lookup.g.cs", MarkdownLanguages.CSharp)
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("", "Configuration.Plan")]
    [InlineData("using Config = Requests.Configuration;", "Config.Plan")]
    public async Task Generate_Should_PreserveAnExternalPlanMember_When_ALeafQualifiesTheReference(
        string import, string expression)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            {{import}}

            namespace Requests;

            public static class Configuration
            {
                public const int Plan = 42;
            }

            [Step]
            public sealed partial record Read
            {
                private Result<int> Execute() => Flow.Ok({{expression}});
            }
            """);

        // act
        var run = test.Run();
        var tree = run.Input.SyntaxTrees.Single();
        var execute = tree.GetRoot(TestContext.Current.CancellationToken).DescendantNodes()
            .OfType<MethodDeclarationSyntax>().Single();
        var invocation = (InvocationExpressionSyntax)execute.ExpressionBody!.Expression;
        var argument = invocation.ArgumentList.Arguments.Single().Expression;
        var member = run.Output.GetSemanticModel(tree)
            .GetSymbolInfo(argument, TestContext.Current.CancellationToken).Symbol;

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal("Requests.Configuration.Plan", member?.ToDisplayString());
    }

    [Theory]
    [InlineData("Fixed", "ReadNumber(owner).Then(number => Format(number, context, Definition))")]
    [InlineData("Authored", "ReadNumber(owner).Then(number => Format(number + 1, context, Definition))")]
    public async Task Generate_Should_EmitAnExecutableDefinition_When_ComposingSyncAndAsyncLeaves(
        string caseName,
        string expression)
    {
        // arrange
        var test = new CompilationTest($$"""
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;
            using static Requests.SExtensions;

            namespace Requests;

            public static partial class S
            {
                [Step]
                internal readonly partial record struct ReadNumber(int Number)
                {
                    private Result<int> Execute() => Ok(Number);
                }

                [Step]
                internal sealed partial record Format(int Number, string Prefix, string Suffix)
                {
                    private ValueTask<Result<string>> Execute() => ValueTask.FromResult(Ok($"{Prefix}{Number}{Suffix}"));
                }
            }

            [Step]
            internal sealed partial record ReadLabel(int owner, string context, string Definition)
            {
                private IStep<string> Execute() => {{expression}};
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.EmitReference();
        Assert.Empty(await run.AnalyzeAsync());
        await run.GetSnapshot(caseName).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_MarkTheSynchronousCalls_When_APlanMixesSyncAndAsyncLeaves()
    {
        // arrange
        var test = new CompilationTest("""
            using System.Threading.Tasks;
            using Foam;
            using static Requests.SExtensions;

            namespace Requests;

            public static partial class S
            {
                [Step]
                internal readonly partial record struct Read(int Value)
                {
                    private Result<int> Execute() => Flow.Ok(Value);
                }

                [Step]
                internal readonly partial record struct Fetch(int Value)
                {
                    private async ValueTask<Result<int>> Execute()
                    {
                        await Task.Yield();
                        return Flow.Ok(Value);
                    }
                }
            }

            [Step]
            internal sealed partial record Calculate(int Start)
            {
                private IStep<int> Execute() => Read(Start).Then(Fetch(Start))
                    .Then(read => Read(read).Then(next => Read(next)));
            }
            """);

        // act
        var run = test.Run();
        var generated = run.GetSource("Foam.PlanNodes.Requests.Calculate.0");

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Contains("PlanNode.CallAsync<", generated, StringComparison.Ordinal);
        Assert.Contains("isSynchronous: true", generated, StringComparison.Ordinal);
        Assert.Contains("PlanNode.Then(", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void Generate_Should_InvokeTheConcreteType_When_AnAsyncStructLeafIsHoisted()
    {
        // arrange
        var test = new CompilationTest("""
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;
            using static Requests.SExtensions;

            namespace Requests;

            public static partial class S
            {
                [Step]
                internal readonly partial record struct AsyncNumber(int Value)
                {
                    private ValueTask<int> Execute() => ValueTask.FromResult(Value);
                }
            }

            [Step]
            internal sealed partial record ReadNumber
            {
                private IStep<int> Execute() => AsyncNumber(42).Then(static value => Ok(value));
            }
            """);

        // act
        var run = test.Run();
        var generated = run.GetSource("Foam.PlanNodes.Requests.ReadNumber.0");

        // assert
        run.AssertValid();
        Assert.Contains(
            "CallAsync<global::System.Int32, global::Requests.S.AsyncNumber>(",
            generated,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Generate_Should_UpdateTheLeafProof_When_ASeparateLeafBecomesAsynchronous()
    {
        // arrange
        const string leaf = """
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;

            namespace Requests;

            public static partial class S
            {
                [Step]
                internal sealed partial record ReadNumber(int Number)
                {
                    private Result<int> Execute() => Ok(Number);
                }
            }
            """;
        var test = new CompilationTest(leaf);
        test.Add("""
            using Foam;
            using static Requests.SExtensions;

            namespace Requests;

            [Step]
            internal sealed partial record ReadTwice(int Number)
            {
                private IStep<int> Execute() => ReadNumber(Number).Then(number => ReadNumber(number));
            }
            """, "ReadTwice.cs");
        var before = test.Run();

        // act
        test.Replace("Steps.cs", leaf.Replace("Result<int> Execute() => Ok(Number)",
            "ValueTask<Result<int>> Execute() => ValueTask.FromResult(Ok(Number))", StringComparison.Ordinal));
        var after = test.Run();
        var fresh = test.RunFresh();

        // assert
        before.AssertValid();
        after.AssertValid();
        Assert.Empty(await after.AnalyzeAsync());
        Assert.Equal(
            fresh.GetSource("Foam.Leaf.Requests.S.ReadNumber"),
            after.GetSource("Foam.Leaf.Requests.S.ReadNumber"));
        Assert.Equal(fresh.GetSource("Foam.Root.Requests.ReadTwice"), after.GetSource("Foam.Root.Requests.ReadTwice"));
        Assert.Equal((1, 1), (after.Count("Foam.Leaf.Sources", IncrementalStepRunReason.Modified),
            after.Count("Foam.Root.Sources", IncrementalStepRunReason.Modified)));
        Assert.Equal((true, false), (IsSynchronous(before), IsSynchronous(after)));
        await after
            .GetSnapshot(previous: before, contractType: "Requests.S+ReadNumber")
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);

        static bool IsSynchronous(RunResult run)
            => run
                .Output.GetTypeByMetadataName("Requests.S+ReadNumber")!
                .GetAttributes()
                .Single(attribute =>
                    attribute.AttributeClass?.ToDisplayString() == typeof(StepContractAttribute).FullName
                )
                .NamedArguments.Any(argument =>
                    argument.Key == nameof(StepContractAttribute.IsSynchronous) && argument.Value.Value is true
                );
    }
}
