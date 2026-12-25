using Foam.Analyzers.Generators;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Tests;

internal static class LoweredPlans
{
    public const string Steps = """
        #nullable enable
        using Foam;

        public sealed record Missing(int Id);

        public sealed record Lease(int Id);

        [Step]
        public partial record Read(int Id)
        {
            private Result<int> Execute() => Id > 0 ? Flow.Ok(Id) : Flow.Error(new Missing(Id));
        }

        [Step]
        public partial record Open
        {
            private Result<Lease> Execute() => Flow.Ok(new Lease(1));
        }

        """;

    public static PlanFileInfo? Lower(string members, string declarations = "")
    {
        var source =
            Steps
            + declarations
            + $$"""
                [Step]
                public partial record Caller(int Id, string? Name)
                {
                    {{members}}
                }
                """;
        var run = new CompilationTest(source).Run();
        var (record, semantics) = run
            .Result.TrackedSteps.Where(static pair => pair.Key.EndsWith(".PlanNodeSemantics", StringComparison.Ordinal))
            .SelectMany(static pair => pair.Value)
            .SelectMany(static step => step.Outputs)
            .Select(static output => (ValueTuple<RecordGenerationInfo, PlanNodeSemanticsInfo>)output.Value)
            .Single(static input => input.Item1.Contract.Name == "Caller");
        return new PlanLowering(record, record.Authored!, semantics).Lower(semantics.Plan);
    }
}
