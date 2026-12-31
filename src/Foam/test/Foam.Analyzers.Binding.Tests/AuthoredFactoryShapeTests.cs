using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Emit;

namespace Foam.Analyzers.Tests;

public sealed class AuthoredFactoryShapeTests
{
    [Theory]
    [InlineData(false, "default", false)]
    [InlineData(true, "default", false)]
    [InlineData(false, "default", true)]
    [InlineData(true, "default", true)]
    [InlineData(false, "chained", false)]
    [InlineData(true, "chained", false)]
    [InlineData(false, "chained", true)]
    [InlineData(true, "chained", true)]
    [InlineData(false, "factory", true)]
    [InlineData(true, "factory", true)]
    public async Task Link_Should_KeepTheCalledFactoryDefaults_When_TheRecordInputsStillMatch(
        bool metadata,
        string shape,
        bool guarded)
    {
        // arrange
        var reference = Reference(metadata, shape, guarded);
        var call = shape == "chained" ? "new Read(Id).Adapt(value: Id)" : "new Read(Id).Adapt(Id)";

        // act
        var missing = Consumer(reference, call).Run();
        var covered = Consumer(reference, $"Checks.Check(Id).Then(_ => {call})").Run();

        // assert
        Assert.Equal(guarded ? ["FOAM401"] : [], missing.GeneratorDiagnostics.Select(static issue => issue.Id));
        covered.AssertValid();
        Assert.Empty(await covered.AnalyzeAsync());
    }

    [Theory]
    [InlineData(false, "reordered", false)]
    [InlineData(true, "reordered", false)]
    [InlineData(false, "reordered", true)]
    [InlineData(true, "reordered", true)]
    [InlineData(false, "fewer", false)]
    [InlineData(true, "fewer", false)]
    [InlineData(false, "fewer", true)]
    [InlineData(true, "fewer", true)]
    public async Task Link_Should_RejectOnlyGuardedCalls_When_TheFactoryInputsCannotBeMappedToTheRecord(
        bool metadata,
        string shape,
        bool guarded)
    {
        // arrange
        var reference = Reference(metadata, shape, guarded);
        var call = shape == "fewer" ? "new Read(Id).Adapt(Id)" : "new Read(Id).Adapt(7, Id)";
        var test = Consumer(reference, call);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Equal(guarded ? ["FOAM201"] : [], issues.Select(static issue => issue.Id));
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static issue => issue.Severity == DiagnosticSeverity.Error));
    }

    private static CompilationTest Consumer(MetadataReference reference, string call)
        => new(
            $$"""
            using Foam;
            using Adapters;
            namespace App;
            [Step] public sealed partial record Read(int Id)
            {
                private int Execute() => Id;
            }

            [Step] public sealed partial record Run(int Id)
            {
                private IStep<int> Execute() => {{call}};
            }
            """,
            reference: reference);

    private static MetadataReference Reference(bool metadata, string shape, bool guarded)
    {
        var recordAttribute = guarded && shape != "factory" ? "[Requires<MayWrite>] " : "";
        var valueInput = shape == "factory" ? "[Requires<MayWrite>] int value" : "int value";
        var inputs = shape switch
        {
            "reordered" => $"this IStep<int> child, int tag, {valueInput}",
            "fewer" => $"this IStep<int> child, {valueInput}",
            _ => $"this IStep<int> child, {valueInput}, int tag = 7"
        };
        var factory =
            $"[StepFactory] public static Adapt Adapt({inputs}) => new(child, value, "
            + (shape == "fewer" ? "7);" : "tag);");
        var library = new CompilationTest(
            $$"""
            using Foam;
            namespace Adapters;
            public sealed class MayWrite;

            [Step, StepContract([])]
            public readonly record struct Adapt(IStep<int> Child, {{recordAttribute}}int Value, int Tag = 1) : IStep<int>
            {
                public static Plan<Adapt, int> Plan { get; } = new(
                    PlanNode.CallAsync<Adapt, IStep<int>, int>(static (ref step, _) => step.Child,
                        contract: new() { DispatchedChildInput = 0 }));

                public static PlanNode<Adapt, int> __FoamSharedPlan => Plan.Root;
                IPlan<int> IStep<int>.Plan => Plan;
            }

            public static partial class Checks
            {
                [Step, StepContract([])]
                public readonly record struct Check([Ensures<MayWrite>] int Value) : IStep<int>
                {
                    public static Plan<Check, int> Plan { get; } = new(
                        PlanNode.LeafAsync<Check, int>(static (ref step, _) => new(Flow.Ok(step.Value)),
                            CallContract.Empty, []));

                    IPlan<int> IStep<int>.Plan => Plan;
                }
            }

            public static class ChecksExtensions
            {
                extension(Checks)
                {
                    [StepFactory] public static Checks.Check Check([Ensures<MayWrite>] int value) => new(value);
                }
            }

            public static class AdaptStepExtensions
            {
                {{factory}}
            }
            """,
            "Adapters").Compilation;
        if (!metadata)
        {
            return library.ToMetadataReference();
        }

        using var image = new MemoryStream();
        var emitted = library.Emit(
            image,
            options: new EmitOptions(metadataOnly: true),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));
        return MetadataReference.CreateFromImage(image.ToArray());
    }
}
