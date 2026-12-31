using System.Reflection;
using System.Runtime.Loader;

namespace Foam.Analyzers.Tests;

public partial class RecoveryTests
{
    [Theory]
    [InlineData("Mapped()", true, true, "Derived")]
    [InlineData("Exact()", true, false, "Bound")]
    [InlineData("Exact()", true, false, "Bound", true)]
    [InlineData("First ? Mapped() : Exact()", true, true, "Derived")]
    [InlineData("First ? Mapped() : Exact()", false, true, "Bound")]
    [InlineData("First ? Exact() : Mapped()", true, true, "Bound")]
    [InlineData("First ? Exact() : Mapped()", false, true, "Derived")]
    public async Task Generate_Should_PreserveImportedRuntimeTagBounds_ThroughDownstreamRecovery(
        string expression,
        bool first,
        bool hasBound,
        string tag,
        bool nullBounds = false)
    {
        var exactBounds = nullBounds ? ", RuntimeTagBounds = null!" : "";
        var producer = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            using static Store.SExtensions;
            using System.Threading.Tasks;
            namespace Store;

            public record Bound;
            public sealed record Derived : Bound;
            public sealed record Missing;

            public static partial class S
            {
                [Step] public sealed partial record Load
                {
                    private Result<int> Execute() => Error(new Missing());
                }

                [Step] public sealed partial record Mapped
                {
                    private static Bound Replacement() => new Derived();
                    private IStep<int> Execute() => Load().MapError(_ => Replacement());
                }
            }

            [StepContract(typeof(Bound){{exactBounds}})] public sealed record Exact : IStep<int>
            {
                private static readonly Plan<Exact, int> s_plan = new(
                    PlanNode.LeafAsync<Exact, int>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<int> IStep<int>.Plan => s_plan;

                private ValueTask<Result<int>> Execute(StepContext context)
                    => new((Result<int>)Error<Bound>(new Derived()));
            }

            public static partial class Steps
            {
                [StepFactory] public static Exact Exact() => new();
            }
            """,
            "Store").Run();
        var producerReference = producer.EmitReference(metadataOnly: true);
        var relay = new CompilationTest(
            $$"""
            using Foam;
            using static Store.SExtensions;
            using static Store.Steps;
            namespace App;

            [Step] public sealed partial record Relay(bool First)
            {
                private IStep<int> Execute() => {{expression}};
            }
            """,
            "App",
            producerReference).Run();
        var client = new CompilationTest(
            """
            using Foam;
            using App;
            namespace Client;

            [Step] public sealed partial record Downstream(bool First)
            {
                private IStep<int> Execute() => new Relay(First).OrElse(error => error);
            }
            """,
            "Client",
            relay.EmitReference(metadataOnly: true));
        client.AddReference(producerReference);
        var downstream = client.Run();
        Assert.Empty(await relay.AnalyzeAsync());
        Assert.Empty(await downstream.AnalyzeAsync());
        var context = new AssemblyLoadContext(nameof(RecoveryTests), isCollectible: true);

        try
        {
            var store = LoadAssembly(context, producer);
            var relayType = LoadAssembly(context, relay).GetType("App.Relay", throwOnError: true)!;
            var downstreamType = LoadAssembly(context, downstream).GetType("Client.Downstream", throwOnError: true)!;
            var bound = store.GetType("Store.Bound", throwOnError: true)!;
            var derived = store.GetType("Store.Derived", throwOnError: true)!;
            var expectedTag = store.GetType($"Store.{tag}", throwOnError: true)!;

            foreach (var stepType in new[] { relayType, downstreamType })
            {
                var contract = stepType.GetCustomAttribute<StepContractAttribute>()!;
                Assert.Equal([bound], contract.Errors);
                Assert.Equal(hasBound ? [bound] : [], contract.RuntimeTagBounds);

                var step = (IStep<int>)Activator.CreateInstance(stepType, [first])!;
                var outcome = await TestExecutor.ExecuteAsync(
                    step,
                    cancellationToken: TestContext.Current.CancellationToken);
                Assert.Equal(expectedTag, outcome.Error.Type);
                Assert.IsType(derived, outcome.Error.Value);
                Assert.Same(outcome.Error.Value, ProjectImportedError(step, outcome.Error));
                if (!hasBound)
                {
                    AssertRejectsImportedError(step, CreateTaggedFailure(derived, outcome.Error.Value));
                }
            }
        }
        finally
        {
            context.Unload();
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task Generate_Should_MatchImportedBoundsByIdentity_When_ErrorsHaveTheSameName(
        bool useTwinAsBound,
        bool referenceTwinInConsumer)
    {
        var main = new CompilationTest(
            """
            namespace Identity;
            public record Bound;
            public sealed record Derived : Bound;
            """,
            "MainErrors").Run();
        var twin = new CompilationTest("namespace Identity; public record Bound;", "TwinErrors").Run();
        var mainReference = main.EmitReference(metadataOnly: true);
        var twinReference = twin.EmitReference(metadataOnly: true).WithAliases(["Twin"]);
        var bound = useTwinAsBound ? "Twin::Identity.Bound" : "global::Identity.Bound";
        var producerTest = new CompilationTest(
            $$"""
            extern alias Twin;
            using Foam;
            using System.Threading.Tasks;
            namespace Producer;

            [StepContract(typeof(global::Identity.Bound), RuntimeTagBounds = new[] { typeof({{bound}}) })]
            public sealed record Supply : IStep<int>
            {
                private static readonly Plan<Supply, int> s_plan = new(
                    PlanNode.LeafAsync<Supply, int>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<int> IStep<int>.Plan => s_plan;

                private ValueTask<Result<int>> Execute(StepContext context)
                    => new((Result<int>)Flow.Error<global::Identity.Bound>(new global::Identity.Derived()));
            }

            public static class Steps
            {
                [StepFactory] public static Supply Supply() => new();
            }
            """,
            "IdentityProducer",
            mainReference);
        producerTest.AddReference(twinReference);
        var producer = producerTest.Run();
        var consumerTest = new CompilationTest(
            """
            using Foam;
            using static Producer.Steps;
            namespace Consumer;

            [Step] public sealed partial record Relay
            {
                private IStep<int> Execute() => Supply();
            }
            """,
            "IdentityConsumer",
            producer.EmitReference(metadataOnly: true));
        consumerTest.AddReference(mainReference);
        if (referenceTwinInConsumer)
        {
            consumerTest.AddReference(twinReference);
        }

        var consumer = consumerTest.Run();
        Assert.Empty(await consumer.AnalyzeAsync());
        var context = new AssemblyLoadContext(nameof(RecoveryTests), isCollectible: true);

        try
        {
            var mainAssembly = LoadAssembly(context, main);
            var twinAssembly = LoadAssembly(context, twin);
            LoadAssembly(context, producer);
            var relay = LoadAssembly(context, consumer).GetType("Consumer.Relay", throwOnError: true)!;
            var contract = relay.GetCustomAttribute<StepContractAttribute>()!;
            var boundType = mainAssembly.GetType("Identity.Bound", throwOnError: true)!;
            var derivedType = mainAssembly.GetType("Identity.Derived", throwOnError: true)!;
            var twinType = twinAssembly.GetType("Identity.Bound", throwOnError: true)!;
            Assert.Equal([boundType], contract.Errors);

            var step = (IStep<int>)Activator.CreateInstance(relay)!;
            var outcome = await TestExecutor.ExecuteAsync(
                step,
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(boundType, outcome.Error.Type);
            Assert.IsType(derivedType, outcome.Error.Value);
            Assert.Same(outcome.Error.Value, ProjectImportedError(step, outcome.Error));

            var derivedTag = CreateTaggedFailure(derivedType, outcome.Error.Value);
            if (useTwinAsBound)
            {
                AssertRejectsImportedError(step, derivedTag);
            }
            else
            {
                Assert.Same(derivedTag.Value, ProjectImportedError(step, derivedTag));
            }

            AssertRejectsImportedError(step, CreateTaggedFailure(twinType, Activator.CreateInstance(twinType)!));
            Assert.Equal(useTwinAsBound ? [] : [boundType], contract.RuntimeTagBounds);
        }
        finally
        {
            context.Unload();
        }
    }

    private static object? ProjectImportedError(IStep<int> step, Failure failure)
    {
        var typed = step.GetType()
            .GetInterfaces()
            .Single(type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ITypedStep<,>));
        var resultType = typed.GetGenericArguments()[1];
        var projected = resultType.GetMethod("From")!.Invoke(null, [(Result<int>)failure])!;
        var error = resultType.GetProperty("Error")!.GetValue(projected)!;
        return error.GetType().GetNestedType("IUnionMembers")!.GetProperty("Value")!.GetValue(error);
    }

    private static void AssertRejectsImportedError(IStep<int> step, Failure failure)
        => Assert.IsType<InvalidOperationException>(
            Assert.Throws<TargetInvocationException>(() => ProjectImportedError(step, failure)).InnerException);

    private static Failure CreateTaggedFailure(Type tag, object value)
        => (Failure)typeof(Flow).GetMethod(nameof(Flow.Error))!.MakeGenericMethod(tag).Invoke(null, [value])!;
}
