using System.Text;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Nodes.Serialization;
using HotChocolate.Fusion.Policies;
using HotChocolate.Fusion.Types;
using HotChocolate.Fusion.Types.Rewriters;
using Microsoft.Extensions.ObjectPool;
using static HotChocolate.Fusion.Planning.ExtendedRequirementAliasTests;

namespace HotChocolate.Fusion.Execution.Serialization;

public class ExtendedRequirementAliasSerializationTests : FusionTestBase
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Parse_Should_PreserveBindingAndLogicalField_When_ExtendedRequirementRoundTrips(bool inline)
    {
        // arrange
        var schema = inline ? ComposeInlineSchema() : ComposeProfileSchema(TrimMap, "String");
        var plan = PlanOperation(schema, inline ? InlineQuery : ConflictingNameQuery);
        var formatter = new JsonOperationPlanFormatter();
        var json = formatter.Format(plan);
        var parser = CreateParser(schema);

        // act
        var parsed = parser.Parse(Encoding.UTF8.GetBytes(json));
        var consumer = parsed.AllNodes.OfType<OperationExecutionNode>().Single(n => n.SchemaName == "b");
        var requirement = GetDisplayRequirement(consumer);
        var dependency = ValueSelectionToSelectionSetRewriter.Rewrite([requirement.Map]);

        // assert
        Assert.Equal(inline ? null : "fusion__requirement_name_0", requirement.InternalAlias);
        Assert.Equal(inline ? InlineMap : TrimMap, requirement.Map.ToString());
        dependency.ToString(indented: false).MatchInlineSnapshot(inline ? "{}" : "{ name(short: true) }");
        formatter.Format(parsed).MatchInlineSnapshot(json);
    }

    [Fact]
    public void Parse_Should_PreserveAliasAndPath_When_NestedInlineRequirementRoundTrips()
    {
        // arrange
        var schema = ComposeNestedInlineSchema();
        var plan = PlanOperation(schema, NestedInlineQuery);
        var formatter = new JsonOperationPlanFormatter();
        var json = formatter.Format(plan);
        var parser = CreateParser(schema);

        // act
        var parsed = parser.Parse(Encoding.UTF8.GetBytes(json));
        var consumer = parsed.AllNodes.OfType<OperationExecutionNode>().Single(n => n.SchemaName == "b");
        var requirement = GetDisplayRequirement(consumer);

        // assert
        Assert.Equal("fusion__requirement_name_0", requirement.InternalAlias);
        Assert.Equal("$.products.details", requirement.Path.ToString());
        Assert.Equal(TrimMap, requirement.Map.ToString());
        formatter.Format(parsed).MatchInlineSnapshot(json);
    }

    [Fact]
    public void Parse_Should_PreservePolicyGates_When_RepeatedAliasedRequirementRoundTrips()
    {
        // arrange
        var schema = ComposeProtectedProfileSchema(RepeatedNameMap);
        var plan = PlanOperation(schema, ConflictingNameQuery);
        var formatter = new JsonOperationPlanFormatter();
        var json = formatter.Format(plan);
        var parser = CreateParser(schema);

        // act
        var parsed = parser.Parse(Encoding.UTF8.GetBytes(json));
        var consumer = parsed.AllNodes.OfType<OperationExecutionNode>().Single(n => n.SchemaName == "b");
        var requirement = GetDisplayRequirement(consumer);

        // assert
        Assert.Equal("fusion__requirement_name_0", requirement.InternalAlias);
        Assert.Equal(RepeatedNameMap, requirement.Map.ToString());
        formatter.Format(parsed).MatchInlineSnapshot(json);
    }

    private static JsonOperationPlanParser CreateParser(FusionSchemaDefinition schema)
    {
        var compiler = new OperationCompiler(schema, new DefaultObjectPoolProvider().CreateFieldMapPool());
        return new JsonOperationPlanParser(compiler, TestPolicyResolver.Create());
    }
}
