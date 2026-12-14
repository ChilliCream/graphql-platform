using System.Text;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Nodes.Serialization;
using HotChocolate.Fusion.Policies;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using Microsoft.Extensions.ObjectPool;

namespace HotChocolate.Fusion.Planning;

public sealed class DeferredDependencyFreeRequirementTests : FusionTestBase
{
    private const string DeferredQuery = "{ product { id ... @defer { label } } }";
    private const string RouterContext = """
        input RouterContext @routerContext {
            tenant: String! @fromRouterContext(path: "$.tenant")
        }
        """;

    [Theory]
    [InlineData("$context.tenant", false)]
    [InlineData("$context.tenant", true)]
    [InlineData("$(\"tenant\")", false)]
    [InlineData("$(\"tenant\")", true)]
    public void Plan_Should_KeepMappedArgument_When_DeferredLookupNeedsNoParentFieldForIt(string map, bool roundTrip)
    {
        // arrange
        var schema = CreateSchema(map);

        // act
        var plan = CreatePlan(schema, DeferredQuery, roundTrip);

        // assert
        AssertDeferredLookup(plan, map, "String!", "a", "id", 2, "__fusion_1_id", "__fusion_2_tenant",
            """query Op_defer_1($__fusion_1_id: ID!, $__fusion_2_tenant: String! = "fallback") { productById(id: $__fusion_1_id) { label(tenant: $__fusion_2_tenant) } }""");
    }

    [Theory]
    [InlineData("$context.tenant", false)]
    [InlineData("$context.tenant", true)]
    [InlineData("$(\"tenant\")", false)]
    [InlineData("$(\"tenant\")", true)]
    public void Plan_Should_KeepMappedArgument_When_LabelIsNotDeferred(string map, bool roundTrip)
    {
        // arrange
        var schema = CreateSchema(map);

        // act
        var plan = CreatePlan(schema, "{ product { id label } }", roundTrip);

        // assert
        Assert.Empty(plan.IncrementalPlans);
        var fetch = (OperationExecutionNode)plan.AllNodes.Single();
        var tenant = Assert.Single(fetch.GetRequirementsArray());
        Assert.Equal(("String!", map, 0), (tenant.Type.ToString(), tenant.Map.ToString(), tenant.ContextRoots.Length));
        GetSource(fetch).MatchInlineSnapshot(
            $$"""query {{fetch.Operation.Name}}(${{tenant.Key}}: String! = "fallback") { product { id label(tenant: ${{tenant.Key}}) } }""");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Plan_Should_RouteStructuralRead_When_DeferredMapAlsoReadsRouterContext(bool roundTrip)
    {
        // arrange
        const string map = "locale ?? $context.tenant";
        var schema = ComposeSchema(
            """
            # name: a
            type Query { product: Product }
            type Product @key(fields: "id") { id: ID! locale: String }
            """,
            $$"""
            # name: b
            {{RouterContext}}
            type Query { productById(id: ID!): Product @lookup @internal }
            type Product @key(fields: "id") {
                id: ID!
                label(tenant: String = "fallback" @require(field: {{new StringValueNode(map)}})): String
            }
            """);

        // act
        var plan = CreatePlan(schema, DeferredQuery, roundTrip);

        // assert
        AssertDeferredLookup(plan, map, "String", "b", "id locale", 3, "__fusion_3_id", "__fusion_2_tenant",
            """query Op_defer_2($__fusion_2_tenant: String = "fallback", $__fusion_3_id: ID!) { productById(id: $__fusion_3_id) { label(tenant: $__fusion_2_tenant) } }""");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Plan_Should_ReuseParentId_When_DeferredObjectMapReadsOnlyRouterContext(bool roundTrip)
    {
        // arrange
        const string map = "{ tenant: $context.tenant }";
        var schema = CreateSchemaWithLabel(
            $"options: LabelArgs @require(field: {new StringValueNode(map)})",
            "input LabelArgs { tenant: String! }");

        // act
        var plan = CreatePlan(schema, DeferredQuery, roundTrip);

        // assert
        AssertDeferredLookup(plan, map, "LabelArgs", "a", "id", 2, "__fusion_1_id", "__fusion_2_options",
            """query Op_defer_1($__fusion_1_id: ID!, $__fusion_2_options: LabelArgs) { productById(id: $__fusion_1_id) { label(options: $__fusion_2_options) } }""");
    }

    private static FusionSchemaDefinition CreateSchema(string map)
        => CreateSchemaWithLabel(
            $"tenant: String! = \"fallback\" @require(field: {new StringValueNode(map)})", "");

    private static FusionSchemaDefinition CreateSchemaWithLabel(string labelArgument, string inputTypes)
        => ComposeSchema($$"""
            {{RouterContext}}
            {{inputTypes}}

            type Query {
                product: Product
                productById(id: ID!): Product @lookup @internal
            }

            type Product @key(fields: "id") {
                id: ID!
                label({{labelArgument}}): String
            }
            """);

    private static OperationPlan CreatePlan(FusionSchemaDefinition schema, string query, bool roundTrip)
    {
        var plan = PlanOperation(schema, query);
        if (!roundTrip)
        {
            return plan;
        }

        var compiler = new OperationCompiler(schema, new DefaultObjectPoolProvider().CreateFieldMapPool());
        var parser = new JsonOperationPlanParser(compiler, TestPolicyResolver.Create());
        return parser.Parse(Encoding.UTF8.GetBytes(new JsonOperationPlanFormatter().Format(plan)));
    }

    private static void AssertDeferredLookup(
        OperationPlan plan,
        string map,
        string mappedType,
        string lookupSchema,
        string parentFields,
        int importCount,
        string idKey,
        string mappedKey,
        string lookupDocument)
    {
        var producer = (OperationExecutionNode)plan.AllNodes.Single();
        var deferred = plan.IncrementalPlans.Single();
        var lookup = (OperationExecutionNode)deferred.AllNodes.Single();
        var requirements = lookup.GetRequirementsArray();
        var id = requirements.Single(r => r.Key == idKey);
        var mapped = requirements.Single(r => r.Key == mappedKey);

        Assert.Equal(("a", lookupSchema, producer.Id, "$.product", 2, importCount),
            (producer.SchemaName, lookup.SchemaName, deferred.ParentNodeId,
                deferred.DeliveryGroups.Single().Path?.ToString(), requirements.Length, deferred.Requirements.Length));
        Assert.Equal([producer.Id], lookup.ParentDependencies);
        Assert.Equal(("ID!", "id", "$.product", 0), Describe(id));
        Assert.Equal((mappedType, map, "$.product", 0), Describe(mapped));
        Assert.Equal(new[] { Describe(id), Describe(mapped) },
            new[]
            {
                Describe(deferred.Requirements.Single(r => r.Key == id.Key)),
                Describe(deferred.Requirements.Single(r => r.Key == mapped.Key))
            });

        new[] { GetSource(producer), GetSource(lookup) }.MatchInlineSnapshots(
        [
            $$"""query {{producer.Operation.Name}} { product { {{parentFields}} } }""",
            lookupDocument
        ]);
    }

    private static (string Type, string Map, string Path, int ContextRootCount) Describe(OperationRequirement requirement)
        => (requirement.Type.ToString(), requirement.Map.ToString(indented: false), requirement.Path.ToString(), requirement.ContextRoots.Length);

    private static string GetSource(OperationExecutionNode node) => Encoding.UTF8.GetString(node.Operation.Value.Span);
}
