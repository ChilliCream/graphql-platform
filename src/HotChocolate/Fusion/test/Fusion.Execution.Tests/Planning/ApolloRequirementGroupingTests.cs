using System.Buffers;
using System.Text.Json;
using HotChocolate.Buffers;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Nodes.Serialization;
using HotChocolate.Fusion.Execution.Results;
using HotChocolate.Fusion.Policies;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using Microsoft.Extensions.ObjectPool;
using DefaultErrorHandler = HotChocolate.Execution.Errors.DefaultErrorHandler;
using SelectionPath = HotChocolate.Execution.SelectionPath;

namespace HotChocolate.Fusion.Planning;

public sealed class ApolloRequirementGroupingTests : FusionTestBase
{
    [Theory]
    [InlineData("shippingUsd shippingEur isExpensiveCategory")]
    [InlineData("shippingEur shippingUsd isExpensiveCategory")]
    [InlineData("shippingUsd shippingEur")]
    [InlineData("shippingEur shippingUsd")]
    [InlineData("usd: price(currency: \"USD\") eur: price(currency: \"EUR\") shippingUsd shippingEur")]
    [InlineData("shippingUsd shippingEur shippingUsdAgain")]
    [InlineData("shippingEur shippingUsd shippingUsdAgain")]
    public void Plan_Should_SeparateLookups_When_RequirementsReadDifferentCurrencies(string selections)
    {
        // arrange
        var schema = ComposeSchema(ConsumerSchema, ProducerSchema);

        // act
        var plan = PlanOperation(schema, $"{{ products {{ upc name {selections} }} }}");

        // assert
        foreach (var candidate in new[] { plan, RoundTrip(schema, plan) })
        {
            var groups = GetRepresentations(schema, candidate);
            Assert.Equal(2, groups.Count);
            var usd = groups.Single(t => t.Key.Contains("shippingUsd", StringComparer.Ordinal));
            var eur = groups.Single(t => t.Key.Contains("shippingEur", StringComparer.Ordinal));
            Assert.Equal(selections.Contains("shippingUsdAgain", StringComparison.Ordinal),
                usd.Key.Contains("shippingUsdAgain", StringComparer.Ordinal));
            Assert.Equal(selections.Contains("isExpensiveCategory", StringComparison.Ordinal) ? 1 : 0,
                groups.Count(t => t.Key.Contains("isExpensiveCategory", StringComparer.Ordinal)));
            MatchRepresentations(usd, 11, 22);
            MatchRepresentations(eur, 22, 44);
        }
    }

    [Fact]
    public void Plan_Should_ShareLookup_When_RequirementsReadTheSameCurrency()
    {
        // arrange
        var schema = ComposeSchema(ConsumerSchema, ProducerSchema);

        // act
        var plan = PlanOperation(schema, "{ products { first: shippingUsd second: shippingUsdAgain } }");

        // assert
        foreach (var candidate in new[] { plan, RoundTrip(schema, plan) })
        {
            var group = Assert.Single(GetRepresentations(schema, candidate));
            Assert.Equal(["shippingUsd", "shippingUsdAgain"], group.Key.Order(StringComparer.Ordinal));
            MatchRepresentations(group, 11, 22);
        }
    }

    private static OperationPlan RoundTrip(FusionSchemaDefinition schema, OperationPlan plan)
    {
        using var buffer = new PooledArrayWriter();
        new JsonOperationPlanFormatter().Format(buffer, plan);
        var compiler = new OperationCompiler(
            schema,
            new DefaultObjectPool<OrderedDictionary<string, List<FieldSelectionNode>>>(
                new DefaultPooledObjectPolicy<OrderedDictionary<string, List<FieldSelectionNode>>>()));
        return new JsonOperationPlanParser(compiler, TestPolicyResolver.Create()).Parse(buffer.WrittenMemory);
    }

    private static Dictionary<string[], string> GetRepresentations(FusionSchemaDefinition schema, OperationPlan plan)
    {
        using var arena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(
            arena, schema, DefaultErrorHandler.Default, plan.Operation, ErrorHandlingMode.Propagate,
            includeFlags: default, deferFlags: default, pathSegmentLocalPoolCapacity: 16);

        var producer = plan.AllNodes.OfType<OperationExecutionNode>().Single(t => t.SchemaName == "b");
        var products = GetFields(producer.Operation).Single().SelectionSet!.Selections.OfType<FieldNode>().ToArray();
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            data = new { products = new[] { CreateProduct(products, 1), CreateProduct(products, 2) } }
        });
        var document = SourceResultDocument.Parse(sourceArena, payload, payload.Length);
        Assert.True(store.AddPartialResults(SelectionPath.Root,
            [new SourceSchemaResult(CompactPath.Root, document)], producer.ResultSelectionSet, containsErrors: false));

        var groups = new Dictionary<string[], string>();
        foreach (var node in plan.AllNodes)
        {
            if (node is ApolloOperationExecutionNode single)
            {
                AddGroup(single.Lookup, single.Target, single.Requirements);
            }
            else if (node is ApolloOperationBatchExecutionNode batch)
            {
                for (var i = 0; i < batch.Operations.Length; i++)
                {
                    var operation = (SingleOperationDefinition)batch.Operations[i];
                    AddGroup(batch.Lookups[i], operation.Target, operation.Requirements);
                }
            }
        }

        return groups;

        void AddGroup(ApolloEntityLookup lookup, SelectionPath target, ReadOnlySpan<OperationRequirement> requirements)
        {
            var entities = GetFields(lookup.Operation).Single();
            var fields = ((InlineFragmentNode)entities.SelectionSet!.Selections.Single()).SelectionSet.Selections;
            var consumers = fields.OfType<FieldNode>().Select(t => t.Name.Value).ToArray();
            var representation = store.CreateRepresentationVariableValue(
                target, [], requirements, lookup.RepresentationShape, lookup.EntityTypeName,
                lookup.RepresentationsVariableName);
            using var json = JsonDocument.Parse(representation.Value.AsSequence());
            var values = json.RootElement.GetProperty(lookup.RepresentationsVariableName).EnumerateArray()
                .Select(t => new SortedDictionary<string, JsonElement>(
                    t.EnumerateObject().ToDictionary(p => p.Name, p => p.Value), StringComparer.Ordinal));
            groups.Add(consumers, JsonSerializer.Serialize(values));
        }
    }

    private static IEnumerable<FieldNode> GetFields(OperationSourceText operation)
        => Utf8GraphQLParser.Parse(operation.Value.Span).Definitions.OfType<OperationDefinitionNode>().Single()
            .SelectionSet.Selections.OfType<FieldNode>();

    private static Dictionary<string, object> CreateProduct(FieldNode[] fields, int product)
        => fields.ToDictionary<FieldNode, string, object>(
            t => t.Alias?.Value ?? t.Name.Value,
            t => t.Name.Value switch
            {
                "upc" => $"p{product}",
                "name" => $"Product {product}",
                "weight" => product,
                "price" => ((StringValueNode)t.Arguments.Single().Value).Value == "USD" ? 11 * product : 22 * product,
                "category" => new { averagePrice = 11 * product },
                "__typename" => "Product",
                _ => throw new InvalidOperationException(t.Name.Value)
            });

    private static void MatchRepresentations(KeyValuePair<string[], string> group, int firstPrice, int secondPrice)
    {
        var category1 = group.Key.Contains("isExpensiveCategory", StringComparer.Ordinal)
            ? "\"category\":{\"averagePrice\":11},"
            : "";
        var category2 = category1.Length > 0 ? "\"category\":{\"averagePrice\":22}," : "";
        group.Value.MatchInlineSnapshot(
            $$"""
            [{"__typename":"Product",{{category1}}"price":{{firstPrice}},"upc":"p1","weight":1},
            {"__typename":"Product",{{category2}}"price":{{secondPrice}},"upc":"p2","weight":2}]
            """.ReplaceLineEndings(""));
    }

    private const string ConsumerSchema =
        """
        # name: a
        extend schema
          @link(url: "https://specs.apollo.dev/federation/v2.11", import: ["@key", "@external", "@requires"])

        type Product @key(fields: "upc") {
          upc: ID!
          price(currency: String!): Int! @external
          weight: Int! @external
          category: Category! @external
          shippingUsd: Int! @requires(fields: "price(currency: \"USD\") weight")
          shippingEur: Int! @requires(fields: "price(currency: \"EUR\") weight")
          shippingUsdAgain: Int! @requires(fields: "price(currency: \"USD\") weight")
          isExpensiveCategory: Boolean! @requires(fields: "category { averagePrice }")
        }

        type Category @external {
          averagePrice: Int!
        }
        """;

    private const string ProducerSchema =
        """
        # name: b
        extend schema
          @link(url: "https://specs.apollo.dev/federation/v2.11", import: ["@key"])

        type Query {
          products: [Product!]!
        }

        type Product @key(fields: "upc") {
          upc: ID!
          name: String!
          price(currency: String!): Int!
          weight: Int!
          category: Category!
        }

        type Category {
          averagePrice: Int!
        }
        """;
}
