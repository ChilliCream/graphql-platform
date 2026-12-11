using System.Globalization;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Rewriters;
using HotChocolate.Fusion.Policies;
using HotChocolate.Language;
using Microsoft.Extensions.ObjectPool;

namespace HotChocolate.Fusion.Planning.Search;

public sealed class DependencyDepthTests : FusionTestBase
{
    [Theory]
    [InlineData(true, 37.5)]
    [InlineData(false, 82.5)]
    public void Plan_Should_CostThirtySevenPointFive_When_FourSchemasAddOneFieldEach(
        bool useDependencyDepth,
        double expectedCost)
    {
        // arrange
        var shape = PlannerShapes.Independent(4);
        var options = new OperationPlannerOptions { UseDependencyDepth = useDependencyDepth };

        // act
        var (_, cost) = PlanWithCost(shape, options);

        // assert
        Assert.Equal(expectedCost, cost.PathCost);
        cost.StepDepths.Values.Order().Select(depth => depth.ToString(CultureInfo.InvariantCulture))
            .MatchInlineSnapshots(useDependencyDepth ? ["1", "2", "2", "2", "2"] : ["1", "2", "3", "4", "5"]);
    }

    [Theory]
    [InlineData(8, 54)]
    [InlineData(3, 57)]
    public void Plan_Should_PlaceLookupOneLevelDeeper_When_KeyComesFromAnotherLookup(
        int fanoutThreshold,
        double expectedCost)
    {
        // arrange
        var shape = PlannerShapes.WithAlternateKey(4);
        var options = new OperationPlannerOptions
        {
            UseDependencyDepth = true,
            FanoutPenaltyThreshold = fanoutThreshold
        };

        // act
        var (plan, cost) = PlanWithCost(shape, options);

        // assert
        Assert.Equal(expectedCost, cost.PathCost);
        plan.AllNodes.OrderBy(node => node.SchemaName, StringComparer.Ordinal)
            .Select(node => $"{node.SchemaName}: {cost.StepDepths[node.Id]}")
            .MatchInlineSnapshots(["a: 1", "s0: 2", "s1: 2", "s2: 2", "s3: 2", "se: 3"]);
    }

    private static (OperationPlan Plan, OperationPlanner.PlanSearchCost Cost) PlanWithCost(
        (string[] Schemas, string Operation) shape,
        OperationPlannerOptions options)
    {
        var schema = ComposeSchema(shape.Schemas);
        var rewriter = new DocumentRewriter(schema, removeStaticallyExcludedSelections: true);
        var document = rewriter.RewriteDocument(Utf8GraphQLParser.Parse(shape.Operation), operationName: null);
        var operation = document.Definitions.OfType<OperationDefinitionNode>().Single();
        var pool = new DefaultObjectPool<OrderedDictionary<string, List<FieldSelectionNode>>>(
            new DefaultPooledObjectPolicy<OrderedDictionary<string, List<FieldSelectionNode>>>());
        var planner = new OperationPlanner(schema, new OperationCompiler(schema, pool), options, TestPolicyResolver.Create());
        var plan = planner.CreatePlan("operation", "hash", "hash", operation, out var cost, default);
        return (plan, cost);
    }
}
