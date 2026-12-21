using System.Globalization;
using System.Text;

namespace HotChocolate.Fusion.Planning.Search;

[Collection(SerialPlannerSearchCollection.Name)]
public sealed class PlannerSearchEfficiencyTests(ITestOutputHelper output) : FusionTestBase
{
    [Theory]
    [InlineData(8)]
    [InlineData(12)]
    [InlineData(16)]
    public void CreatePlan_Should_PlanLinearly_When_ProductExtendedByManySchemasWithRequire(int extensionCount)
    {
        // arrange
        var schemas = new List<string>
        {
            """
            # name: catalog
            type Query { productById(id: ID!): Product @lookup }
            type Product { id: ID! name: String weight: Int! }
            """,
            """
            # name: shipping
            type Query { productById(id: ID! @is(field: "id")): Product @lookup @internal }
            type Product {
                id: ID!
                deliveryEstimate(weight: Int! @require(field: "weight")): String
            }
            """
        };
        var operation = new StringBuilder("{ productById(id: \"1\") { name deliveryEstimate");

        for (var i = 0; i < extensionCount; i++)
        {
            var schemaName = string.Create(CultureInfo.InvariantCulture, $"ext{i}");
            var fieldName = string.Create(CultureInfo.InvariantCulture, $"field{i}");
            schemas.Add(
                $$"""
                # name: {{schemaName}}
                type Query { lookup_{{schemaName}}(id: ID! @is(field: "id")): Product @lookup @internal }
                type Product { id: ID! {{fieldName}}: String }
                """);
            operation.Append(' ').Append(fieldName);
        }

        operation.Append(" } }");
        var compositeSchema = ComposeSchema([.. schemas]);

        // act
        var plan = PlanOperation(compositeSchema, operation.ToString());

        // assert
        var measures = PlanMeasures.Measure(plan);
        output.WriteLine($"Product + {extensionCount} extensions: {plan.ExpandedNodes} expanded nodes, {measures}");
        Assert.Equal(new PlanMeasures(extensionCount + 2, 2, 0), measures);
        Assert.InRange(plan.ExpandedNodes, 1, (2 * extensionCount) + 10);
    }

    [Fact]
    public void CreatePlan_Should_PlanLinearly_When_SchemaHasUnrelatedProvides()
    {
        // arrange
        const int count = 12;
        var (baseSchemas, operation) = PlannerShapes.Independent(count);
        var schemas = baseSchemas.ToList();
        schemas.Add(
            """
            # name: unrelated_a
            type Query { order: Order }
            type Order { id: ID! item: OrderItem @provides(fields: "label") }
            type OrderItem @key(fields: "id") { id: ID! label: String @external }
            """);
        schemas.Add(
            """
            # name: unrelated_b
            type Query { itemById(id: ID! @is(field: "id")): OrderItem @lookup @internal }
            type OrderItem @key(fields: "id") { id: ID! label: String }
            """);
        var compositeSchema = ComposeSchema([.. schemas]);

        // act
        var plan = PlanOperation(compositeSchema, operation);

        // assert
        var measures = PlanMeasures.Measure(plan);
        output.WriteLine($"Unrelated @provides, N = {count}: {plan.ExpandedNodes} expanded nodes");
        Assert.Equal(new PlanMeasures(count + 1, 2, 0), measures);
        Assert.InRange(plan.ExpandedNodes, 1, (2 * count) + 2);
    }

    [Fact]
    public void CreatePlan_Should_PlanLinearly_When_ManySchemasExtendEntityWithSatisfiedRequires()
    {
        // arrange
        const int count = 12;
        var schemas = new List<string>
        {
            """
            # name: catalog
            type Query { productById(id: ID!): Product @lookup }
            type Product { id: ID! name: String weight: Int! }
            """
        };
        var operation = new StringBuilder("{ productById(id: \"1\") { name");

        for (var i = 0; i < count; i++)
        {
            var schemaName = string.Create(CultureInfo.InvariantCulture, $"r{i}");
            var fieldName = string.Create(CultureInfo.InvariantCulture, $"computed{i}");
            schemas.Add(
                $$"""
                # name: {{schemaName}}
                type Query { lookup_{{schemaName}}(id: ID! @is(field: "id")): Product @lookup @internal }
                type Product {
                    id: ID!
                    {{fieldName}}(weight: Int! @require(field: "weight")): String
                }
                """);
            operation.Append(' ').Append(fieldName);
        }

        operation.Append(" } }");
        var compositeSchema = ComposeSchema([.. schemas]);

        // act
        var plan = PlanOperation(compositeSchema, operation.ToString());

        // assert
        var measures = PlanMeasures.Measure(plan);
        output.WriteLine($"12 @require extensions: {plan.ExpandedNodes} expanded nodes, {measures}");
        Assert.Equal(new PlanMeasures(count + 1, 2, 0), measures);
        Assert.InRange(plan.ExpandedNodes, 1, (4 * count) + 4);
    }

    [Fact]
    public void CreatePlan_Should_PlanLinearly_When_QueryUsesInlineFragmentAndTypeName()
    {
        // arrange
        const int count = 12;
        var (schemas, _) = PlannerShapes.Independent(count);
        var operation = new StringBuilder("{ userById(id: \"1\") { name ... on User { __typename");

        for (var i = 0; i < count; i++)
        {
            operation.Append(CultureInfo.InvariantCulture, $" field{i}");
        }

        operation.Append(" } } }");
        var compositeSchema = ComposeSchema(schemas);

        // act
        var plan = PlanOperation(compositeSchema, operation.ToString());

        // assert
        var measures = PlanMeasures.Measure(plan);
        output.WriteLine($"Inline fragment + __typename, N = {count}: {plan.ExpandedNodes} expanded nodes");
        Assert.Equal(new PlanMeasures(count + 1, 2, 0), measures);
        Assert.InRange(plan.ExpandedNodes, 1, (2 * count) + 2);
    }

    [Fact]
    public void CreatePlan_Should_PlanLinearly_When_NestedEntitiesSelectShareableKeyField()
    {
        // arrange
        const int count = 12;
        var (schemas, _) = PlannerShapes.Nested(count);
        var operation = new StringBuilder("{ userById(id: \"1\") { name");

        for (var i = 0; i < count; i++)
        {
            operation.Append(CultureInfo.InvariantCulture, $" field{i} nest{i} {{ id detail }}");
        }

        operation.Append(" } }");
        var compositeSchema = ComposeSchema(schemas);

        // act
        var plan = PlanOperation(compositeSchema, operation.ToString());

        // assert
        var measures = PlanMeasures.Measure(plan);
        output.WriteLine($"Nested with shareable id, N = {count}: {plan.ExpandedNodes} expanded nodes");
        Assert.Equal(new PlanMeasures(count + 2, 3, 0), measures);
        Assert.InRange(plan.ExpandedNodes, 1, (2 * count) + 4);
    }

    [Fact]
    public void CreatePlan_Should_PlanLinearly_When_QuerySelectsManyIndependentRootFields()
    {
        // arrange
        const int count = 12;
        var schemas = new List<string>(count);
        var operation = new StringBuilder("{");

        for (var i = 0; i < count; i++)
        {
            var schemaName = string.Create(CultureInfo.InvariantCulture, $"root{i}");
            var fieldName = string.Create(CultureInfo.InvariantCulture, $"field{i}");
            schemas.Add(
                $$"""
                # name: {{schemaName}}
                type Query { {{fieldName}}: String }
                """);
            operation.Append(' ').Append(fieldName);
        }

        operation.Append(" }");
        var compositeSchema = ComposeSchema([.. schemas]);

        // act
        var plan = PlanOperation(compositeSchema, operation.ToString());

        // assert
        var measures = PlanMeasures.Measure(plan);
        output.WriteLine($"12 independent root fields: {plan.ExpandedNodes} expanded nodes");
        Assert.Equal(new PlanMeasures(count, 1, 0), measures);
        Assert.InRange(plan.ExpandedNodes, 1, (2 * count) + 2);
    }

    [Fact]
    public void CreatePlan_Should_DeduplicateStates_When_ShareableFieldsHaveArgumentsAndNestedObjects()
    {
        // arrange
        const int count = 10;
        var schemas = new List<string>
        {
            """
            # name: a
            type Query { productById(id: ID!): Product @lookup }
            type Product { id: ID! name: String }
            """
        };
        var operation = new StringBuilder("{ productById(id: \"1\") { name");

        for (var i = 0; i < count; i++)
        {
            var prev = (i + count - 1) % count;
            var schemaName = string.Create(CultureInfo.InvariantCulture, $"s{i}");
            schemas.Add(
                $$"""
                # name: {{schemaName}}
                type Query { lookup_{{schemaName}}(id: ID! @is(field: "id")): Product @lookup @internal }
                type Product {
                    id: ID!
                    metric{{i}}(unit: String!): Metric @shareable
                    metric{{prev}}(unit: String!): Metric @shareable
                }
                type Metric {
                    amount: Float @shareable
                    unit: String @shareable
                }
                """);
            operation.Append(CultureInfo.InvariantCulture, $" metric{i}(unit: \"USD\") {{ amount unit }}");
        }

        operation.Append(" } }");
        var compositeSchema = ComposeSchema([.. schemas]);

        // act
        var plan = PlanOperation(compositeSchema, operation.ToString());

        // assert
        var measures = PlanMeasures.Measure(plan);
        output.WriteLine($"Shareable with args & nested objects, N = {count}: {plan.ExpandedNodes} expanded nodes");
        Assert.Equal(new PlanMeasures((count / 2) + 1, 2, 0), measures);
        Assert.InRange(plan.ExpandedNodes, 1, 5_000);
    }
}
