using System.Text;
using System.Text.Json;
using HotChocolate.Features;
using HotChocolate.Fusion.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Nodes.Serialization;
using HotChocolate.Fusion.Policies;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using Microsoft.Extensions.ObjectPool;

namespace HotChocolate.Fusion.Planning;

public class RequirementDefaultTests : FusionTestBase
{
    private const string RouterContext =
        """
        input RouterContext @routerContext {
            locale: String @fromEnvironmentVariable(name: "LOCALE")
        }
        """;

    [Fact]
    public void Plan_Should_PreserveSourceDefault_When_ExtendedRequirementIsOmitted()
    {
        // arrange
        var schema = CreateContextSchema("String! = \"fallback\"");
        using var suppliedVariables = JsonDocument.Parse("{}");

        // act
        var operation = GetSubgraphOperation(PlanOperation(schema, "{ field }"));
        var variable = operation.VariableDefinitions.Single();
        var success = VariableCoercionHelper.TryCoerceVariableValues(
            new FeatureProvider(), schema, operation.VariableDefinitions, suppliedVariables.RootElement,
            ignoreAdditionalInputFields: false, out var values, out var error);

        // assert
        Assert.Equal("String!", variable.Type.ToString());
        Assert.Equal("fallback", Assert.IsType<StringValueNode>(variable.DefaultValue).Value);
        Assert.True(success, error?.Message);
        Assert.Equal("fallback", ((StringValueNode)values![variable.Variable.Name.Value].Value).Value);
    }

    [Fact]
    public void Plan_Should_PreserveExplicitNull_When_ExtendedRequirementIsNullable()
    {
        // arrange
        var schema = CreateContextSchema("String = \"fallback\"");
        var operation = GetSubgraphOperation(PlanOperation(schema, "{ field }"));
        var variable = operation.VariableDefinitions.Single();
        using var suppliedVariables = JsonDocument.Parse($$"""{ "{{variable.Variable.Name.Value}}": null }""");

        // act
        var success = VariableCoercionHelper.TryCoerceVariableValues(
            new FeatureProvider(), schema, operation.VariableDefinitions, suppliedVariables.RootElement,
            ignoreAdditionalInputFields: false, out var values, out var error);

        // assert
        Assert.Equal("fallback", Assert.IsType<StringValueNode>(variable.DefaultValue).Value);
        Assert.True(success, error?.Message);
        Assert.IsType<NullValueNode>(values![variable.Variable.Name.Value].Value);
    }

    [Fact]
    public void Plan_Should_RejectExplicitNull_When_ExtendedRequirementIsNonNull()
    {
        // arrange
        var schema = CreateContextSchema("String! = \"fallback\"");
        var operation = GetSubgraphOperation(PlanOperation(schema, "{ field }"));
        var variable = operation.VariableDefinitions.Single();
        using var suppliedVariables = JsonDocument.Parse($$"""{ "{{variable.Variable.Name.Value}}": null }""");

        // act
        var success = VariableCoercionHelper.TryCoerceVariableValues(
            new FeatureProvider(), schema, operation.VariableDefinitions, suppliedVariables.RootElement,
            ignoreAdditionalInputFields: false, out var values, out var error);

        // assert
        Assert.Equal("fallback", Assert.IsType<StringValueNode>(variable.DefaultValue).Value);
        Assert.False(success);
        Assert.Null(values);
        Assert.Equal("The value is not a non-null value.", error?.Message);
    }

    [Fact]
    public void Plan_Should_NotAddDefault_When_ExtendedRequirementHasNoSourceDefault()
    {
        // arrange
        var schema = CreateContextSchema("String");

        // act
        var operation = GetSubgraphOperation(PlanOperation(schema, "{ field }"));

        // assert
        Assert.Null(Assert.Single(operation.VariableDefinitions).DefaultValue);
    }

    [Fact]
    public void Plan_Should_PreserveOnlyExtendedDefaults_When_RequirementsArePlannedThroughLookup()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: a
            type Query {
                product: Product
            }

            type Product @key(fields: "id") {
                id: ID!
                locale: String
            }
            """,
            $$"""
            # name: b
            type Query {
                productById(id: ID!): Product @lookup @internal
            }

            type Product @key(fields: "id") {
                id: ID!
                field(
                    regular: String = "ordinary" @require(field: "locale")
                    mapped: String = "fallback" @require(field: "locale ?? $context.locale")
                ): String
            }

            {{RouterContext}}
            """);

        // act
        var plan = PlanOperation(schema, "{ product { field } }");
        var operation = GetSubgraphOperation(plan, "b");

        // assert
        Assert.Equal(3, operation.VariableDefinitions.Count);
        Assert.Null(operation.VariableDefinitions.Single(v => v.Variable.Name.Value.EndsWith("_regular")).DefaultValue);
        var mapped = operation.VariableDefinitions.Single(v => v.Variable.Name.Value.EndsWith("_mapped"));
        Assert.Equal("fallback", Assert.IsType<StringValueNode>(mapped.DefaultValue).Value);
    }

    [Fact]
    public void Plan_Should_RoundTripSourceDefault_When_ExtendedRequirementHasDefault()
    {
        // arrange
        var schema = CreateContextSchema("String! = \"fallback\"");
        var plan = PlanOperation(schema, "{ field }");
        var formatter = new JsonOperationPlanFormatter();
        var json = formatter.Format(plan);
        var compiler = new OperationCompiler(schema, new DefaultObjectPoolProvider().CreateFieldMapPool());
        var parser = new JsonOperationPlanParser(compiler, TestPolicyResolver.Create());

        // act
        var parsed = parser.Parse(Encoding.UTF8.GetBytes(json));

        // assert
        Assert.Equal(json, formatter.Format(parsed));
        var variable = GetSubgraphOperation(parsed).VariableDefinitions.Single();
        Assert.Equal("fallback", Assert.IsType<StringValueNode>(variable.DefaultValue).Value);
    }

    private static FusionSchemaDefinition CreateContextSchema(string valueDeclaration)
        => ComposeSchema(
            $$"""
            type Query {
                field(value: {{valueDeclaration}} @require(field: "$context.locale")): String
            }

            {{RouterContext}}
            """);

    private static OperationDefinitionNode GetSubgraphOperation(OperationPlan plan, string? schemaName = null)
    {
        var node = plan.AllNodes.OfType<OperationExecutionNode>()
            .Single(node => schemaName is null || node.SchemaName == schemaName);
        return (OperationDefinitionNode)Utf8GraphQLParser.Parse(node.Operation.Value.Span).Definitions.Single();
    }

    private sealed class FeatureProvider : IFeatureProvider
    {
        public IFeatureCollection Features { get; } = new FeatureCollection();
    }
}
