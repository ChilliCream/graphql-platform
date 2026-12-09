using System.Buffers;

namespace HotChocolate.CostAnalysis;

internal sealed class BinaryPlanNode(
    PlanNode left,
    PlanNode right,
    CostAnalyses analyses,
    bool isJoin) : PlanNode
{
    private readonly PlanNode _left = left;
    private readonly int _leftDepth = left is BinaryPlanNode binary ? binary._leftDepth + 1 : 0;

    public override bool DependsOnVariables { get; } =
        left.DependsOnVariables || right.DependsOnVariables;

    public override CostEstimate Evaluate(
        ICostVariableValues? variableValues,
        ref VariableValueCostCache cache)
    {
        if (_leftDepth == 0)
        {
            return Apply(_left.Evaluate(variableValues, ref cache), variableValues, ref cache);
        }

        var chain = ArrayPool<BinaryPlanNode>.Shared.Rent(_leftDepth);

        try
        {
            var count = 0;
            var innermost = _left;

            while (innermost is BinaryPlanNode binary)
            {
                chain[count++] = binary;
                innermost = binary._left;
            }

            var value = innermost.Evaluate(variableValues, ref cache);

            while (count > 0)
            {
                value = chain[--count].Apply(value, variableValues, ref cache);
            }

            return Apply(value, variableValues, ref cache);
        }
        finally
        {
            ArrayPool<BinaryPlanNode>.Shared.Return(chain, clearArray: true);
        }
    }

    private CostEstimate Apply(
        CostEstimate leftValue,
        ICostVariableValues? variableValues,
        ref VariableValueCostCache cache)
    {
        var rightValue = right.Evaluate(variableValues, ref cache);
        return isJoin
            ? PlanArithmetic.Join(leftValue, rightValue, analyses)
            : PlanArithmetic.Combine(leftValue, rightValue, analyses);
    }
}
