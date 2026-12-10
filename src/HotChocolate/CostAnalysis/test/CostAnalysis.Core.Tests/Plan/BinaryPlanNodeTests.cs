using System.Diagnostics;

namespace HotChocolate.CostAnalysis;

public sealed class BinaryPlanNodeTests
{
    [Fact]
    public void DependsOnVariables_Should_ReadInnermostOperandEquallyOften_When_MoreNodesAreJoined()
    {
        // arrange
        var shallow = new RecordingPlanNode(Cost(1.0));
        var deep = new RecordingPlanNode(Cost(1.0));
        var shallowNode = JoinConstants(shallow, count: 1);
        var deepNode = JoinConstants(deep, count: 100);

        // act
        var shallowDependsOnVariables = shallowNode.DependsOnVariables;
        var deepDependsOnVariables = deepNode.DependsOnVariables;

        // assert
        Assert.True(shallowDependsOnVariables);
        Assert.True(deepDependsOnVariables);
        Assert.Equal(shallow.DependsOnVariablesReads, deep.DependsOnVariablesReads);
    }

    [Fact]
    public void Evaluate_Should_EvaluateInnermostOperandAtSameDepth_When_MoreNodesAreJoined()
    {
        // arrange
        var shallow = new RecordingPlanNode(Cost(1.0));
        var deep = new RecordingPlanNode(Cost(1.0));
        var shallowNode = JoinConstants(shallow, count: 2);
        var deepNode = JoinConstants(deep, count: 100);

        // act
        shallowNode.Evaluate(variableValues: null);
        deepNode.Evaluate(variableValues: null);

        // assert
        Assert.Equal(shallow.EvaluateStackDepth, deep.EvaluateStackDepth);
    }

    [Fact]
    public void Evaluate_Should_ApplyEachOperationInOrder_When_CombinesAndJoinsAlternate()
    {
        // arrange
        var node = PlanNode.Combine(
            new RecordingPlanNode(Cost(1.0)),
            PlanNode.Constant(Cost(2.0)),
            CostAnalyses.Cost);
        node = PlanNode.Join(node, PlanNode.Constant(Cost(5.0)), CostAnalyses.Cost);
        node = PlanNode.Combine(node, PlanNode.Constant(Cost(3.0)), CostAnalyses.Cost);

        // act
        var estimate = node.Evaluate(variableValues: null);

        // assert
        Assert.Equal(Cost(8.0), estimate);
    }

    private static CostEstimate Cost(double cost)
        => new(FieldCost: cost, TypeCost: cost, MaxResponseSize: null);

    private static PlanNode JoinConstants(PlanNode innermost, int count)
    {
        var node = innermost;

        for (var i = 0; i < count; i++)
        {
            node = PlanNode.Join(node, PlanNode.Constant(Cost(1.0)), CostAnalyses.Cost);
        }

        return node;
    }

    private sealed class RecordingPlanNode(CostEstimate value) : PlanNode
    {
        public int DependsOnVariablesReads { get; private set; }

        public int EvaluateStackDepth { get; private set; }

        public override bool DependsOnVariables
        {
            get
            {
                DependsOnVariablesReads++;
                return true;
            }
        }

        public override CostEstimate Evaluate(
            ICostVariableValues? variableValues,
            ref VariableValueCostCache cache)
        {
            EvaluateStackDepth = new StackTrace().FrameCount;
            return value;
        }
    }
}
