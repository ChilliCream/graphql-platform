using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Planning;

public class ExtendedRequirementAliasTests : FusionTestBase
{
    internal const string TrimMap = "name(short: true)->trim()";
    internal const string ConflictingNameQuery = "{ profile { name(short: false) display } }";
    internal const string InlineMap = "$context.name->trim()";
    internal const string InlineQuery = "{ display }";

    [Theory]
    [InlineData(TrimMap)]
    [InlineData("name(short: true)->trim()->trimEnd()")]
    [InlineData("name(short: true)->trim() ?? name(short: true)->trimEnd()")]
    [InlineData("name(short: true)->trim() ?? $context.name")]
    public void Plan_Should_BindExtendedRead_When_ProducerAliasesOnlyParentKey(string map)
    {
        // arrange
        var schema = ComposeProfileSchema(map, "String");

        // act
        var plan = PlanOperation(schema, ConflictingNameQuery);
        var producer = plan.AllNodes.OfType<OperationExecutionNode>().Single(n => n.SchemaName == "a");
        var requiredName = GetProfileFields(producer).Single(n =>
            n.Name.Value == "name" && n.Arguments.Single().Value is BooleanValueNode { Value: true });
        var consumer = plan.AllNodes.OfType<OperationExecutionNode>().Single(n => n.SchemaName == "b");
        var requirement = GetDisplayRequirement(consumer);

        // assert
        Assert.Equal("fusion__requirement_name_0", requiredName.Alias?.Value);
        Assert.Equal(requiredName.Alias?.Value, requirement.InternalAlias);
        Assert.Equal(map, requirement.Map.ToString());
    }

    [Theory]
    [InlineData("addresses(active: true)->filter(a => a.active->eq(a.enabled))->size()", "Int")]
    [InlineData("addresses(active: true)->first().name->trim()", "String")]
    public void Plan_Should_BindListRoot_When_MapReadsNestedFields(string map, string type)
    {
        // arrange
        var schema = ComposeProfileSchema(map, type);

        // act
        var plan = PlanOperation(schema, "{ profile { addresses(active: false) { name } display } }");
        var producer = plan.AllNodes.OfType<OperationExecutionNode>().Single(n => n.SchemaName == "a");
        var requiredAddresses = GetProfileFields(producer).Single(n =>
            n.Name.Value == "addresses" && n.Arguments.Single().Value is BooleanValueNode { Value: true });
        var consumer = plan.AllNodes.OfType<OperationExecutionNode>().Single(n => n.SchemaName == "b");
        var requirement = GetDisplayRequirement(consumer);

        // assert
        Assert.Equal("fusion__requirement_addresses_0", requiredAddresses.Alias?.Value);
        Assert.Equal(requiredAddresses.Alias?.Value, requirement.InternalAlias);
        Assert.Equal(map, requirement.Map.ToString());
    }

    [Fact]
    public void Plan_Should_NotBindAlias_When_ProducerUsesAuthoredName()
    {
        // arrange
        var schema = ComposeProfileSchema(TrimMap, "String");

        // act
        var plan = PlanOperation(schema, "{ profile { display } }");
        var producer = plan.AllNodes.OfType<OperationExecutionNode>().Single(n => n.SchemaName == "a");
        var requiredName = GetProfileFields(producer).Single(n => n.Name.Value == "name");
        var consumer = plan.AllNodes.OfType<OperationExecutionNode>().Single(n => n.SchemaName == "b");
        var requirement = GetDisplayRequirement(consumer);

        // assert
        Assert.Null(requiredName.Alias);
        Assert.Null(requirement.InternalAlias);
        Assert.Equal(TrimMap, requirement.Map.ToString());
    }

    [Theory]
    [InlineData("name(short: true)->trim() ?? name(short: false)->trim()")]
    [InlineData("name(short: true)->trim() ?? otherName->trim()")]
    public void Plan_Should_NotBindWholeMapAlias_When_ParentKeysDiffer(string map)
    {
        // arrange
        var schema = ComposeProfileSchema(map, "String");

        // act
        var plan = PlanOperation(schema, ConflictingNameQuery);
        var producer = plan.AllNodes.OfType<OperationExecutionNode>().Single(n => n.SchemaName == "a");
        var requiredField = GetProfileFields(producer).Single(n =>
            n.Name.Value == "name" && n.Arguments.Single().Value is BooleanValueNode { Value: true });
        var consumer = plan.AllNodes.OfType<OperationExecutionNode>().Single(n => n.SchemaName == "b");
        var requirement = GetDisplayRequirement(consumer);

        // assert
        Assert.Equal("fusion__requirement_name_0", requiredField.Alias?.Value);
        Assert.Null(requirement.InternalAlias);
        Assert.Equal(map, requirement.Map.ToString());
    }

    internal static FusionSchemaDefinition ComposeInlineSchema()
        => ComposeSchema(
            $$"""
            # name: b
            type Query {
                display(value: String @require(field: "{{InlineMap}}")): String
            }

            input RouterContext @routerContext {
                name: String @fromEnvironmentVariable(name: "NAME")
            }
            """);

    internal static FusionSchemaDefinition ComposeProfileSchema(string map, string valueType)
    {
        var display = $"""display(value: {valueType} @require(field: "{map}")): String""";
        return ComposeSchema(
            """
            # name: a
            type Query {
                profile: Profile
            }

            type Profile @key(fields: "id") {
                id: ID!
                name(short: Boolean!): String
                addresses(active: Boolean!): [Address!]
                otherName: String
            }

            type Address {
                name: String
                active: Boolean!
                enabled: Boolean!
            }

            input RouterContext @routerContext {
                name: String @fromEnvironmentVariable(name: "NAME")
            }
            """,
            $$"""
            # name: b
            type Query {
                profileById(id: ID!): Profile @lookup @internal
            }

            type Profile @key(fields: "id") {
                id: ID!
                {{display}}
            }
            """);
    }

    internal static OperationRequirement GetDisplayRequirement(OperationExecutionNode consumer)
        => consumer.GetRequirementsArray().Single(r => r.Key.EndsWith("_value", StringComparison.Ordinal));

    private static IEnumerable<FieldNode> GetProfileFields(OperationExecutionNode producer)
        => GetRootFields(producer).Single().SelectionSet!.Selections.OfType<FieldNode>();

    private static IEnumerable<FieldNode> GetRootFields(OperationExecutionNode producer)
        => Utf8GraphQLParser.Parse(producer.Operation.Value.Span)
            .Definitions.OfType<OperationDefinitionNode>().Single().SelectionSet.Selections.OfType<FieldNode>();
}
