using System.Text;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Tests;

internal static class AnalyzedPlans
{
    private const string Steps = """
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

        [Step]
        public sealed partial record Observe<T>(IStep<T> Inner)
        {
            private IStep<T> Execute() => Inner;
        }

        """;

    // Writes each node as its kind, its name, and its children. A bang marks open errors, and the colon the value type.
    public static string Outline(string composition)
    {
        var text = new StringBuilder();
        Write(text, Semantics(composition).Plan);
        return text.ToString();
    }

    // The tree after the semantic read, with the facts that lowering reads set on its nodes and operands.
    public static PlanNodeSemanticsInfo Semantics(string composition)
    {
        var source =
            Steps
            + $$"""
                [Step]
                public partial record Caller(int Id)
                {
                    private IStep<int> Execute() => {{composition}};
                }
                """;
        var run = new CompilationTest(source).Run();
        var (_, semantics) = run
            .Result.TrackedSteps.Where(static pair => pair.Key.EndsWith(".PlanNodeSemantics", StringComparison.Ordinal))
            .SelectMany(static pair => pair.Value)
            .SelectMany(static step => step.Outputs)
            .Select(static output => (ValueTuple<RecordGenerationInfo, PlanNodeSemanticsInfo>)output.Value)
            .Single(static input => input.Item1.Contract.Name == "Caller");
        return semantics;
    }

    private static void Write(StringBuilder text, PlanOperationInfo node)
    {
        text.Append(node.FlowKind);
        if (node.FlowName is not null)
        {
            text.Append('(').Append(node.FlowName).Append(')');
        }
        if (node.HasOpenErrors)
        {
            text.Append('!');
        }
        if (node.ValueType is { } type)
        {
            text.Append(':').Append(type);
        }
        if (node.ChildInputIndex >= 0)
        {
            text.Append('#').Append(node.ChildInputIndex);
        }
        if (node.FlowChildren.Count == 0)
        {
            return;
        }

        text.Append('[');
        for (var i = 0; i < node.FlowChildren.Count; i++)
        {
            if (i != 0)
            {
                text.Append(", ");
            }
            Write(text, node.FlowChildren[i]);
        }
        text.Append(']');
    }
}
