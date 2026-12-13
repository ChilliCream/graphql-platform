using System.Text;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Nodes.Serialization;
using HotChocolate.Fusion.Policies;
using HotChocolate.Language;
using Microsoft.Extensions.ObjectPool;
using static HotChocolate.Fusion.Planning.ExtendedRequirementAliasTests;

namespace HotChocolate.Fusion.Planning;

public class DeferredRequirementCollisionTests : FusionTestBase
{
    [Theory]
    [InlineData("id", "{ name(short: true) fusion__requirement_name_0: name(short: false) }")]
    [InlineData("name(short: false)", "{ fusion__requirement_name_0: name(short: true) name(short: false) }")]
    [InlineData("id fusion__requirement_name_0: id", "{ name(short: true) fusion__requirement_name_1: name(short: false) }")]
    public void Plan_Should_PreserveBothVariants_When_DeferredRequirementIsLifted(
        string parentSelection,
        string expectedVariants)
    {
        // arrange
        const string map = "name(short: true) ?? name(short: false)";
        var schema = ComposeProfileSchema(map, "String");
        var plan = PlanOperation(schema, $$"""{ profile { {{parentSelection}} ... @defer { display } } }""");
        var formatter = new JsonOperationPlanFormatter();
        var json = formatter.Format(plan);
        var compiler = new OperationCompiler(schema, new DefaultObjectPoolProvider().CreateFieldMapPool());
        var parser = new JsonOperationPlanParser(compiler, TestPolicyResolver.Create());

        // act
        var parsed = parser.Parse(Encoding.UTF8.GetBytes(json));
        var producer = parsed.AllNodes.OfType<OperationExecutionNode>().Single();
        var source = Utf8GraphQLParser.Parse(producer.Operation.Value.Span)
            .Definitions.OfType<OperationDefinitionNode>().Single();
        var incremental = parsed.IncrementalPlans.Single();
        var imported = incremental.Requirements.Single(r => r.Map.ToString() == map);
        var consumer = incremental.AllNodes.OfType<OperationExecutionNode>().Single(n => n.SchemaName == "b");

        // assert
        GetVariants(source, requirementsOnly: false).MatchInlineSnapshot(expectedVariants);
        GetVariants(parsed.Operation.Definition, requirementsOnly: true).MatchInlineSnapshot(expectedVariants);
        Assert.Equal(imported.Key, GetDisplayRequirement(consumer).Key);
        Assert.Equal("$.profile", imported.Path.ToString());
        Assert.Equal(new[] { producer.Id }, consumer.ParentDependencies.ToArray());
        formatter.Format(parsed).MatchInlineSnapshot(json);
    }

    private static string GetVariants(OperationDefinitionNode operation, bool requirementsOnly)
    {
        var profile = operation.SelectionSet.Selections.OfType<FieldNode>().Single();
        return new SelectionSetNode(
                profile.SelectionSet!.Selections.OfType<FieldNode>()
                    .Where(field => field.Name.Value == "name"
                        && (!requirementsOnly || field.Directives.Any(d => d.Name.Value == "fusion__requirement")))
                    .OrderByDescending(field => ((BooleanValueNode)field.Arguments.Single().Value).Value)
                    .Select(field => field.WithDirectives([]))
                    .ToArray())
            .ToString(indented: false);
    }
}
