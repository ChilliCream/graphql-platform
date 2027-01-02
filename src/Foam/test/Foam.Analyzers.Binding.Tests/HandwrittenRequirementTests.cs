using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class HandwrittenRequirementTests
{
    [Theory]
    [InlineData("public", false)]
    [InlineData("internal", false)]
    [InlineData("private", false)]
    [InlineData("public", true)]
    [InlineData("internal", true)]
    [InlineData("private", true)]
    public async Task Link_Should_CheckTheRecordInput_When_TheHandwrittenFactoryDoesNotRepeatIt(
        string accessibility,
        bool chained)
    {
        // arrange
        var library = Library(accessibility);
        var call = chained ? "Ok(Id).Adapt(Id)" : "Ok(0).Hand(Id, 0)";
        var missing = Consumer(library, call);
        var covered = Consumer(library, $"Lib.Group.Check(Id).Then(_ => {call})");

        // act
        var uncheckedCall = missing.Run();
        var checkedCall = covered.Run();
        checkedCall.AssertValid();
        var result = await ExecuteAsync(library, checkedCall);

        // assert
        Assert.Equal("FOAM401", Assert.Single(uncheckedCall.GeneratorDiagnostics).Id);
        Assert.Empty(await checkedCall.AnalyzeAsync());
        Assert.Equal(7, result);
    }

    [Theory]
    [InlineData("public", false)]
    [InlineData("internal", false)]
    [InlineData("private", false)]
    [InlineData("public", true)]
    [InlineData("internal", true)]
    [InlineData("private", true)]
    public async Task Link_Should_CheckTheRecordInput_When_AHandwrittenStepIsConstructed(
        string accessibility,
        bool sourceReference)
    {
        // arrange
        var library = Library(accessibility, factory: "");
        const string call = "new Lib.Group.Hand(Tag: 0, N: Id)";
        var missing = Consumer(library, call, sourceReference);
        var covered = Consumer(library, $"Lib.Group.Check(Id).Then(_ => {call})", sourceReference);

        // act
        var uncheckedCall = missing.Run();
        var checkedCall = covered.Run();
        checkedCall.AssertValid();
        var result = await ExecuteAsync(library, checkedCall);

        // assert
        Assert.Equal("FOAM401", Assert.Single(uncheckedCall.GeneratorDiagnostics).Id);
        Assert.Empty(await checkedCall.AnalyzeAsync());
        Assert.Equal(7, result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Link_Should_NotGrantAProof_When_AHandwrittenConstructorDeclaresIt(bool sourceReference)
    {
        // arrange
        var library = Library("public", inputAttribute: "[Proves<May>]", factory: "");
        var test = Consumer(library, "new Lib.Group.Hand(Id, 0).Then(_ => Lib.Group.Save(Id))", sourceReference);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM401", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_Should_RequireScope_When_AHandwrittenStepIsConstructed(bool sourceReference)
    {
        // arrange
        var library = Library("internal", inputAttribute: "", factory: "", stepAttribute: "[Requires<Scope>]");
        const string call = "new Lib.Group.Hand(Id, 0)";
        var missing = Consumer(library, call, sourceReference);
        var covered = Consumer(library, $"new Lib.Group.InScope<int>({call})", sourceReference);

        // act
        var unscoped = missing.Run();
        var scoped = covered.Run();
        scoped.AssertValid();
        var result = await ExecuteAsync(library, scoped);

        // assert
        Assert.Equal("FOAM501", Assert.Single(unscoped.GeneratorDiagnostics).Id);
        Assert.Empty(await scoped.AnalyzeAsync());
        Assert.Equal(7, result);
    }

    [Fact]
    public void Link_Should_RejectConstruction_When_ItDoesNotPassTheGuardedRecordInput()
    {
        // arrange
        var library = Library("public", factory: "");
        var test = Consumer(library, "new Lib.Group.Hand()");

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM201", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Theory]
    [InlineData(false, "[Requires<Group.May>]", "", "FOAM201")]
    [InlineData(true, "[Requires<Group.May>]", "", "FOAM201")]
    [InlineData(false, "[Requires<Group.May>]", "[Requires<May>]", "FOAM401")]
    [InlineData(true, "[Requires<Confirmed>]", "[Requires<May>]", "FOAM201")]
    public void Link_Should_RejectNew_When_AFactoryRequirementIsMissingFromTheConstructor(
        bool sourceReference,
        string factoryRequirement,
        string constructorRequirement,
        string expected)
    {
        // arrange
        var library = Library(
            "public",
            constructorRequirement,
            $$"""
            [StepFactory]
            public static Group.Hand Hand(this IStep<int> next, {{factoryRequirement}} int n, int tag)
                => new(next, n, tag);
            """);
        var test = Consumer(library, "new Lib.Group.Hand(Ok(0), Id, 0)", sourceReference);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(expected, Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Link_Should_RejectNew_When_AFactoryWithDifferentArityRequiresItsTypeParameter(bool sourceReference)
    {
        // arrange
        var library = Library(
            "public",
            inputAttribute: "",
            factory: """
            [StepFactory]
            public static Group.Hand Hand<TCondition>(this IStep<int> next, [Requires(nameof(TCondition))] int n, int tag)
                => new(next, n, tag);
            """);
        var test = Consumer(library, "new Lib.Group.Hand(Ok(0), Id, 0)", sourceReference);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM201", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Link_Should_RejectNew_When_AFactoryNamesAnUnresolvedRequirement(
        bool sourceReference,
        bool containingTypeParameter)
    {
        // arrange
        var library = Library(
            "public",
            inputAttribute: "",
            factory: containingTypeParameter
                ? """
                public static class Maker<TCondition>
                {
                    [StepFactory]
                    public static Group.Hand Make<TValue>(
                        IStep<int> next, [Requires(nameof(TCondition))] int n, int tag) => new(next, n, tag);
                }
                """
                : """
                [StepFactory]
                public static Group.Hand Hand(this IStep<int> next, [Requires("Nope")] int n, int tag)
                    => new(next, n, tag);
                """);
        library.AssertValid();
        var test = Consumer(library, "new Lib.Group.Hand(Ok(0), Id, 0)", sourceReference);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM201", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Theory]
    [InlineData(false, "public", false, "FOAM201")]
    [InlineData(true, "public", false, "FOAM201")]
    [InlineData(false, "internal", false, null)]
    [InlineData(true, "internal", false, null)]
    [InlineData(false, "internal", true, "FOAM201")]
    [InlineData(true, "internal", true, "FOAM201")]
    public async Task Link_Should_CountAFactoryRequirement_When_TheConsumerCanAccessTheFactory(
        bool sourceReference,
        string accessibility,
        bool friend,
        string? expected)
    {
        // arrange
        var library = Library(
            "public",
            inputAttribute: "",
            factory: $$"""
            [StepFactory]
            {{accessibility}} static Group.Hand Create(IStep<int> next, [Requires<Group.May>] int n, int tag)
                => new(next, n, tag);
            """,
            assemblyAttributes: friend
                ? "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Consumer\")]"
                : "");
        var test = Consumer(library, "new Lib.Group.Hand(Ok(0), Id, 0)", sourceReference);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Equal(expected is null ? [] : [expected], run.GeneratorDiagnostics.Select(static issue => issue.Id));
        if (expected is null)
        {
            run.AssertValid();
            Assert.Empty(diagnostics);
        }
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public void Link_Should_CompareFactoryRequirements_When_TheFactoryReturnsAnOpenStep(
        bool sourceReference,
        bool matching)
    {
        // arrange
        var condition = matching ? "TCheck" : "TOther";
        var library = GenericLibrary(
            "TCondition",
            "Hand<TCheck> Hand<TCheck, TOther>",
            factoryRequirement: $"[Requires(nameof({condition}))] ");
        var test = Consumer(library, "new Lib.Hand<Lib.May>(Ok(0), Id)", sourceReference);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(matching ? "FOAM401" : "FOAM201", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Theory]
    [InlineData("int tag, int n", "Id, Id", "[Requires<May>]", "FOAM201")]
    [InlineData("int value, int tag", "Id, 0", "[Requires<May>]", "FOAM201")]
    [InlineData("int n", "Id", "[Requires<May>]", "FOAM201")]
    [InlineData("[Requires<Group.May>] int value", "Id", "", "FOAM201")]
    [InlineData("[Requires<Group.May>] int n, int tag", "Id, 0", "", "FOAM401")]
    [InlineData("int tag, int n", "Id, Id", "", null)]
    public async Task Link_Should_EnforceOnlyMappedRequirements_When_AHandwrittenFactoryUsesItsOwnSignature(
        string parameters,
        string arguments,
        string inputAttribute,
        string? expected)
    {
        // arrange
        var library = Library(
            "public",
            inputAttribute,
            $"[StepFactory] public static Group.Hand Hand(this IStep<int> next, {parameters}) => new(next, 7, 0);");
        var test = Consumer(library, $"Ok(0).Hand({arguments})");

        // act
        var run = test.Run();
        var issues = run.GeneratorDiagnostics.Concat(await run.AnalyzeAsync()).Select(static issue => issue.Id);

        // assert
        Assert.Equal(expected is null ? [] : [expected], issues.Distinct());
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static issue => issue.Severity == DiagnosticSeverity.Error));
    }

    [Fact]
    public void Link_Should_RequireTheFactoryCondition_When_OnlyTheRecordConditionHasBeenProved()
    {
        // arrange
        var library = Library(
            "public",
            factory: """
            [StepFactory]
            public static Group.Hand Hand(this IStep<int> next, [Requires<Confirmed>] int n, int tag) => new(next, n, tag);
            """);
        var test = Consumer(library, "Lib.Group.Check(Id).Then(_ => Ok(0).Hand(Id, 0))");

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal(("FOAM403", "global::Lib.Confirmed"), (issue.Id, issue.Properties["foam.fact"]));
    }

    [Fact]
    public async Task Link_Should_RequireScope_When_TheHandwrittenRecordDeclaresIt()
    {
        // arrange
        var library = Library("internal", inputAttribute: "", stepAttribute: "[Requires<Scope>]");
        var missing = Consumer(library, "Ok(0).Hand(Id, 0)");
        var covered = Consumer(library, "new Lib.Group.InScope<int>(Ok(0).Hand(Id, 0))");

        // act
        var unscoped = missing.Run();
        var scoped = covered.Run();
        scoped.AssertValid();
        var result = await ExecuteAsync(library, scoped);

        // assert
        Assert.Equal("FOAM501", Assert.Single(unscoped.GeneratorDiagnostics).Id);
        Assert.Equal(7, result);
    }

    [Fact]
    public void Link_Should_NotGrantAProof_When_OnlyTheHandwrittenRecordInputDeclaresIt()
    {
        // arrange
        var library = Library("public", inputAttribute: "[Proves<May>]");
        var test = Consumer(library, "Ok(0).Hand(Id, 0).Then(_ => Lib.Group.Save(Id))");

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM401", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Theory]
    [InlineData("TCondition", "Hand<TCheck> Hand<TCheck>", "<Lib.May>", "", "May")]
    [InlineData(
        "TCondition, TOther",
        "Hand<TCondition, TOther> Hand<TOther, TCondition>",
        "<Lib.May, Lib.Confirmed>",
        "May",
        "Confirmed")]
    [InlineData("TCondition", "Hand<May> Hand", "", "", "May")]
    public async Task Link_Should_RequireTheReturnedTypeArgument_When_TheFactoryChangesTypeParameters(
        string recordParameters,
        string factory,
        string typeArguments,
        string wrongCheck,
        string condition)
    {
        // arrange
        var library = GenericLibrary(recordParameters, factory);
        var call = $"Ok(0).Hand{typeArguments}(Id)";
        var missing = Consumer(
            library,
            wrongCheck.Length == 0 ? call : $"Lib.Checks.{wrongCheck}Hold(Id).Then(_ => {call})");
        var covered = Consumer(library, $"Lib.Checks.{condition}Hold(Id).Then(_ => {call})");

        // act
        var uncheckedCall = missing.Run();
        var checkedCall = covered.Run();

        // assert
        var issue = Assert.Single(uncheckedCall.GeneratorDiagnostics);
        Assert.Equal(("FOAM401", $"global::Lib.{condition}"), (issue.Id, issue.Properties["foam.fact"]));
        checkedCall.AssertValid();
        Assert.Empty(await checkedCall.AnalyzeAsync());
        Assert.Equal(7, await ExecuteAsync(library, checkedCall));
    }

    [Fact]
    public void Link_Should_RejectTheCall_When_ARecordRequirementStillDependsOnInference()
    {
        // arrange
        var library = GenericLibrary(
            "TCondition, TOther",
            "Hand<TOther, TCondition> Hand<TCondition, TOther>",
            extraInputs: ", TOther Other, TCondition Condition",
            extraParameters: ", TCondition other, TOther condition",
            extraArguments: ", other, condition");
        var test = Consumer(
            library,
            """
            from confirmed in new ReadConfirmed()
            from check in Lib.Checks.MayHold(Id)
            select Ok(0).Hand(Id, new May(), confirmed)
            """);
        test.Add(
            """
            using Foam;
            namespace App;

            [Step] public sealed partial record ReadConfirmed
            {
                private Lib.Confirmed Execute() => new();
            }
            """,
            "Read.cs");

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM201", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Theory]
    [InlineData("new Lib.Confirmed(Id)", false)]
    [InlineData("new Lib.Confirmed(Id)", true)]
    [InlineData("new Lib.Confirmed<Lib.May>(Id)", false)]
    [InlineData("new Lib.Confirmed<Lib.May>(Id)", true)]
    public async Task Link_Should_TrustTheResultFact_When_ConstructionUsesAnAuthoredContract(
        string construction,
        bool sourceReference)
    {
        // arrange
        var library = ContractLibrary();
        var test = Consumer(library, $"{construction}.Then(value => new Lib.Save(value))", sourceReference);

        // act
        var run = test.Run();
        run.AssertValid();
        var result = await ExecuteAsync(library, run);

        // assert
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal(7, result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_Should_TrustTheSuppliedScope_When_ConstructionUsesAnAuthoredContract(bool sourceReference)
    {
        // arrange
        var library = ContractLibrary();
        var test = Consumer(library, "new Lib.Supply<int>(new Lib.Commit(Id))", sourceReference);

        // act
        var run = test.Run();
        run.AssertValid();
        var result = await ExecuteAsync(library, run);

        // assert
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal(7, result);
    }

    [Theory]
    [InlineData("new Lib.Skip(new Lib.Deny(Id))", false)]
    [InlineData("new Lib.Skip(new Lib.Deny(Id))", true)]
    [InlineData("new Lib.Deny(Id).Skip()", false)]
    [InlineData("new Lib.Deny(Id).Skip()", true)]
    [InlineData("new Lib.Skip(new Lib.Check(Id))", false)]
    [InlineData("new Lib.Skip(new Lib.Check(Id))", true)]
    [InlineData("new Lib.Check(Id).Skip()", false)]
    [InlineData("new Lib.Check(Id).Skip()", true)]
    public void Link_Should_RejectTheGuardedStep_When_AHandwrittenWrapperMaySkipItsChild(
        string wrapper,
        bool sourceReference)
    {
        // arrange
        var library = ContractLibrary();
        var test = Consumer(library, $"{wrapper}.Then(_ => new Lib.Save(Id))", sourceReference);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal(
            ("FOAM401", "Lib.Save", "global::Lib.May"),
            (issue.Id, issue.Properties["foam.step"], issue.Properties["foam.fact"]));
    }

    private static RunResult ContractLibrary()
        => new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            namespace Lib;

            public sealed class May;
            public sealed class Scope;
            public sealed record Lost;

            [Step] public sealed partial record Save([Requires<May>] int N)
            {
                private int Execute() => N;
            }

            [Step, Requires<Scope>] public sealed partial record Commit(int N)
            {
                private int Execute([Scoped] Scope scope) => N;
            }

            [Step] public sealed partial record Deny([Proves<May>] int N)
            {
                private Result<Unit> Execute() => Error(new Lost());
            }

            [Step] public sealed partial record Check([Proves<May>] int N)
            {
                private void Execute() { }
            }

            [StepContract([], [typeof(May)], [], [], false)]
            public sealed record Confirmed(int N) : IStep<int>
            {
                public static Plan<Confirmed, int> Plan { get; } = new(
                    PlanNode.LeafAsync<Confirmed, int>(static (ref step, _) => new(Ok(step.N)), CallContract.Empty, []));
                IPlan<int> IStep<int>.Plan => Plan;
            }

            [StepContract([], [], [], [], false, EnsuresTypeParameters = [nameof(TCondition)])]
            public sealed record Confirmed<TCondition>(int N) : IStep<int>
            {
                public static Plan<Confirmed<TCondition>, int> Plan { get; } = new(
                    PlanNode.LeafAsync<Confirmed<TCondition>, int>(
                        static (ref step, _) => new(Ok(step.N)), CallContract.Empty, []));
                IPlan<int> IStep<int>.Plan => Plan;
            }

            [StepContract([], [], [], [typeof(Scope)], true)]
            public sealed record Supply<T>(IStep<T> Child) : IStep<T>
            {
                public static Plan<Supply<T>, T> Plan { get; } = new(
                    PlanNode.CallAsync<Supply<T>, IStep<T>, T>(static (ref step, _) => Provide(step.Child, new Scope())));
                IPlan<T> IStep<T>.Plan => Plan;
            }

            [StepContract([], [], [], [], false, RecoversChild = true)]
            public sealed record Skip(IStep<Unit> Child) : IStep<Unit>
            {
                public static Plan<Skip, Unit> Plan { get; } = new(
                    PlanNode.LeafAsync<Skip, Unit>(static (ref _, _) => new(Ok()), CallContract.Empty, []));
                IPlan<Unit> IStep<Unit>.Plan => Plan;
            }

            public static class SkipStepExtensions
            {
                [StepFactory]
                public static Skip Skip(this IStep<Unit> child) => new(child);
            }
            """,
            "Library",
            withImplementationOutput: true).Run();

    private static RunResult GenericLibrary(
        string recordParameters,
        string factory,
        string extraInputs = "",
        string extraParameters = "",
        string extraArguments = "",
        string factoryRequirement = "")
        => new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            namespace Lib;

            public sealed class May;
            public sealed class Confirmed;

            public static partial class Checks
            {
                [Step] public sealed partial record MayHold([Proves<May>] int N)
                {
                    private Result<Unit> Execute() => Ok();
                }

                [Step] public sealed partial record ConfirmedHold([Proves<Confirmed>] int N)
                {
                    private Result<Unit> Execute() => Ok();
                }
            }

            [StepContract([], [], [], [], false)]
            public readonly record struct Hand<{{recordParameters}}>(
                IStep<int> Next, [Requires(nameof(TCondition))] int N{{extraInputs}}) : IStep<int>
            {
                public static Plan<Hand<{{recordParameters}}>, int> Plan { get; } = new(
                    PlanNode.LeafAsync<Hand<{{recordParameters}}>, int>(
                        static (ref step, _) => new(Ok(step.N)), CallContract.Empty, []));

                IPlan<int> IStep<int>.Plan => Plan;
            }

            public static class HandStepExtensions
            {
                [StepFactory]
                public static {{factory}}(this IStep<int> next, {{factoryRequirement}}int n{{extraParameters}})
                    => new(next, n{{extraArguments}});
            }
            """,
            "Library",
            withImplementationOutput: true).Run();

    private static RunResult Library(
        string accessibility,
        string inputAttribute = "[Requires<May>]",
        string factory =
            "[StepFactory] public static Group.Hand Hand(this IStep<int> next, int n, int tag) => new(next, n, tag);",
        string stepAttribute = "",
        string assemblyAttributes = "")
        => new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            {{assemblyAttributes}}
            namespace Lib;

            public sealed class Confirmed;
            internal sealed class Scope;

            public static partial class Group
            {
                {{accessibility}} sealed class May;

                [Step] public sealed partial record Check([Proves<May>] int N)
                {
                    private Result<Unit> Execute() => Ok();
                }

                [Step] public sealed partial record Save([Requires<May>] int N)
                {
                    private int Execute() => N;
                }

                [Step] public sealed partial record InScope<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Provide(Child, new Scope());
                }

                {{stepAttribute}}
                [StepContract([], [], [], [], false)]
                public readonly record struct Hand({{(
                factory.Length == 0 ? "" : "IStep<int> Next, ")}}{{inputAttribute}} int N, int Tag) : IStep<int>
                {
                    public static Plan<Hand, int> Plan { get; } = new(
                        PlanNode.LeafAsync<Hand, int>(static (ref step, _) => new(Ok(step.N)), CallContract.Empty, []));

                    IPlan<int> IStep<int>.Plan => Plan;
                }

                [StepContract([], [], [], [], false)]
                public readonly record struct Adapt(IStep<int> Child, {{inputAttribute}} int N) : IStep<int>
                {
                    public static Plan<Adapt, int> Plan { get; } = new(
                        PlanNode.CallAsync<Adapt, IStep<int>, int>(static (ref step, _) => step.Child,
                            contract: new() { DispatchedChildInput = 0 }));

                    IPlan<int> IStep<int>.Plan => Plan;
                }
            }

            public static class HandStepExtensions
            {
                {{factory}}
            }

            public static class AdaptStepExtensions
            {
                [StepFactory]
                public static Group.Adapt Adapt(this IStep<int> child, int n) => new(child, n);
            }
            """,
            "Library",
            withImplementationOutput: true).Run();

    private static CompilationTest Consumer(RunResult library, string body, bool sourceReference = false)
        => new(
            $$"""
            using Foam;
            using Lib;
            using static Foam.Flow;
            namespace App;

            [Step] public sealed partial record Run(int Id)
            {
                private IStep<int> Execute() => {{body}};
            }

            public static class Probe
            {
                public static async System.Threading.Tasks.Task<int> ExecuteAsync()
                    => (await new StepExecutor().ExecuteAsync(new Run(7))).Value;
            }
            """,
            reference: sourceReference
                ? library.Output.ToMetadataReference()
                : library.EmitReference(metadataOnly: true),
            withImplementationOutput: true);

    private static async Task<int> ExecuteAsync(RunResult library, RunResult consumer)
    {
        var context = new AssemblyLoadContext(nameof(HandwrittenRequirementTests), isCollectible: true);
        try
        {
            Load(library);
            var probe = Load(consumer).GetType("App.Probe", throwOnError: true)!;
            return await (Task<int>)probe.GetMethod("ExecuteAsync")!.Invoke(null, null)!;
        }
        finally
        {
            context.Unload();
        }

        System.Reflection.Assembly Load(RunResult run)
        {
            using var image = new MemoryStream();
            var emitted = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));
            image.Position = 0;
            return context.LoadFromStream(image);
        }
    }
}
