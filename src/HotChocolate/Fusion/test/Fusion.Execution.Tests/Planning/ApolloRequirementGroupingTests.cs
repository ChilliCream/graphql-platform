using System.Buffers;
using System.Text;
using System.Text.Json;
using HotChocolate.Buffers;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Nodes.Serialization;
using HotChocolate.Fusion.Execution.Results;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Options;
using HotChocolate.Fusion.Policies;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Text.Json;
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

    [Theory]
    [InlineData("categoryUsd categoryEur")]
    [InlineData("categoryEur categoryUsd")]
    public void Plan_Should_SeparateLookups_When_NestedRequirementsReadDifferentCurrencies(string selections)
    {
        // arrange
        var schema = ComposeSchema(NestedConsumerSchema, NestedProducerSchema);

        // act
        var plan = PlanOperation(schema, $"{{ products {{ {selections} }} }}");

        // assert
        foreach (var candidate in new[] { plan, RoundTrip(schema, plan) })
        {
            var groups = GetNestedRepresentations(schema, candidate, out _);
            Assert.Equal(2, groups.Count);
            MatchNestedRepresentations(groups.Single(t => t.Key.SequenceEqual(["categoryUsd"])).Value, 13, 37);
            MatchNestedRepresentations(groups.Single(t => t.Key.SequenceEqual(["categoryEur"])).Value, 71, 97);
        }
    }

    [Fact]
    public void Plan_Should_PreserveClientRead_When_NestedRequirementUsesDifferentCurrency()
    {
        // arrange
        var schema = ComposeSchema(NestedConsumerSchema, NestedProducerSchema);

        // act
        var plan = PlanOperation(schema,
            """{ products { upc catalog: category { euros: averagePrice(currency: "EUR") } categoryUsd } }""");

        // assert
        foreach (var candidate in new[] { plan, RoundTrip(schema, plan) })
        {
            var group = Assert.Single(GetNestedRepresentations(schema, candidate, out var data));
            Assert.Equal(["categoryUsd"], group.Key);
            MatchNestedRepresentations(group.Value, 13, 37);
            data.MatchInlineSnapshot(
                """
                {"products":[{"upc":"p1","catalog":{"euros":71},"categoryUsd":null},
                {"upc":"p2","catalog":{"euros":97},"categoryUsd":null}]}
                """.ReplaceLineEndings(""));
        }
    }

    [Fact]
    public void Plan_Should_ShareLookup_When_NestedRequirementsReadTheSameCurrency()
    {
        // arrange
        var schema = ComposeSchema(NestedConsumerSchema, NestedProducerSchema);

        // act
        var plan = PlanOperation(schema, "{ products { categoryUsd categoryUsdAgain } }");

        // assert
        foreach (var candidate in new[] { plan, RoundTrip(schema, plan) })
        {
            var group = Assert.Single(GetNestedRepresentations(schema, candidate, out _));
            Assert.Equal(["categoryUsd", "categoryUsdAgain"], group.Key.Order(StringComparer.Ordinal));
            MatchNestedRepresentations(group.Value, 13, 37);
        }
    }

    [Theory]
    [InlineData("WholesaleCategory", 1)]
    [InlineData("RetailCategory", 2)]
    public void Plan_Should_GroupScopedRequirements_OnlyWhenConcreteChildTypesDoNotOverlap(
        string eurScope,
        int expectedGroups)
    {
        // arrange
        var consumer = NestedConsumerSchema
            .Replace("""category { averagePrice(currency: \"USD\") }""",
                """category { ... on RetailCategory { averagePrice(currency: \"USD\") } }""",
                StringComparison.Ordinal)
            .Replace("""category { averagePrice(currency: \"EUR\") }""",
                $$"""category { ... on {{eurScope}} { averagePrice(currency: \"EUR\") } }""",
                StringComparison.Ordinal);
        var consumerSdl = WithCategoryTypes(consumer, " @external") + """

            extend type Product {
              wholesalePrice: Int!
                @requires(fields: "category { ... on WholesaleCategory { averagePrice(currency: \"EUR\") } }")
            }
            """;
        var producerSdl = WithCategoryTypes(NestedProducerSchema, "");
        var log = new CompositionLog();
        var options = new SchemaComposerOptions { Merger = { EnableGlobalObjectIdentification = true } };
        var result = new SchemaComposer(
            [new SourceSchemaText("a", consumerSdl), new SourceSchemaText("b", producerSdl)], options, log).Compose();
        Assert.True(result.IsSuccess, string.Join(Environment.NewLine, log.Select(entry => entry.Message)));
        var schema = FusionSchemaDefinition.Create(result.Value.ToSyntaxNode());

        // act
        var plan = PlanOperation(schema, "{ products { categoryUsd categoryEur } }");

        // assert
        foreach (var candidate in new[] { plan, RoundTrip(schema, plan) })
        {
            var groups = GetNestedRepresentations(schema, candidate, out _);
            Assert.Equal(expectedGroups, groups.Count);
            if (expectedGroups == 1)
            {
                var group = groups.Single();
                Assert.Equal(["categoryEur", "categoryUsd"], group.Key.Order(StringComparer.Ordinal));
                MatchScopedRepresentations(group.Value, ",\"averagePrice\":13", ",\"averagePrice\":97");
            }
            else
            {
                MatchScopedRepresentations(groups.Single(t => t.Key.SequenceEqual(["categoryUsd"])).Value,
                    ",\"averagePrice\":13", "");
                MatchScopedRepresentations(groups.Single(t => t.Key.SequenceEqual(["categoryEur"])).Value,
                    ",\"averagePrice\":71", "");
            }
        }
    }

    [Theory]
    [InlineData("usd eur", false, "eur,usd")]
    [InlineData("eur usd", false, "eur,usd")]
    [InlineData("... on Node { usd eur }", false, "eur,usd")]
    [InlineData("usd eur", true, "eur,usd")]
    [InlineData("eur usd", true, "eur,usd")]
    [InlineData("usd usdAgain", false, "usd usdAgain")]
    [InlineData("usd usdAgain", true, "usd usdAgain")]
    public void Plan_Should_GroupRequirementsByCompatibility_When_EntityInterfaceHasNoImplementors(
        string consumers,
        bool scopedRead,
        string expectedGroups)
    {
        // arrange
        var usdRead = scopedRead
            ? """... on Node { price(currency: \"USD\") }"""
            : """price(currency: \"USD\")""";
        var schema = ComposeSchema(
            """
            # name: a
            extend schema @link(url: "https://specs.apollo.dev/federation/v2.11", import: ["@key"])
            type Query { subject: Node }
            interface Node @key(fields: "id") { id: ID! price(currency: String!): Int! }
            """,
            $$"""
            # name: b
            extend schema @link(url: "https://specs.apollo.dev/federation/v2.11",
              import: ["@key", "@interfaceObject", "@external", "@requires"])
            type Node @key(fields: "id") @interfaceObject {
              id: ID!
              price(currency: String!): Int! @external
              usd: Int! @requires(fields: "{{usdRead}}")
              eur: Int! @requires(fields: "price(currency: \"EUR\")")
              usdAgain: Int! @requires(fields: "price(currency: \"USD\")")
            }
            """);
        var type = schema.Types.GetType("Node", allowInaccessibleFields: true);

        // act
        var plan = PlanOperation(schema, $"{{ subject {{ {consumers} }} }}");

        // assert
        Assert.Empty(schema.GetPossibleTypes(type, includeInaccessible: true));
        foreach (var candidate in new[] { plan, RoundTrip(schema, plan) })
        {
            var lookups = candidate.AllNodes.SelectMany<ExecutionNode, ApolloEntityLookup>(
                node => node switch
                {
                    ApolloOperationExecutionNode single => [single.Lookup],
                    ApolloOperationBatchExecutionNode batch => batch.Lookups.ToArray(),
                    _ => []
                });
            var groups = lookups.Select(lookup =>
            {
                var entities = GetFields(lookup.Operation).Single();
                var fragment = (InlineFragmentNode)entities.SelectionSet!.Selections.Single();
                var fields = fragment.SelectionSet.Selections.OfType<FieldNode>();
                return string.Join(
                    ' ', fields.Select(t => t.Name.Value).Order(StringComparer.Ordinal));
            });
            Assert.Equal(expectedGroups.Split(','), groups.Order(StringComparer.Ordinal));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Plan_Should_ReadConcreteResponseNames_When_RequirementIsUnqualified(bool roundTrip)
    {
        // arrange
        var scopedConsumer = NestedConsumerSchema
            .Replace("""category { averagePrice(currency: \"USD\") }""",
                """category { ... on RetailCategory { averagePrice(currency: \"USD\") } }""",
                StringComparison.Ordinal)
            .Replace("""category { averagePrice(currency: \"EUR\") }""",
                """category { ... on WholesaleCategory { averagePrice(currency: \"EUR\") } }""",
                StringComparison.Ordinal);
        var schema = ComposeSchema(
            WithCategoryTypes(scopedConsumer, " @external"),
            WithCategoryTypes(NestedProducerSchema, ""));
        var unqualifiedMap = HotChocolate.Fusion.Language.FieldSelectionMapParser.Parse(
            """category.averagePrice(currency: "USD")""");
        var lookupPlan = PlanOperation(schema, "{ products { categoryUsd } }");
        var producerPlan = PlanOperation(schema,
            """
            { products { upc category {
                __typename
                averagePrice(currency: "EUR")
                ... on RetailCategory { retail: averagePrice(currency: "USD") }
                ... on WholesaleCategory { wholesale: averagePrice(currency: "USD") }
            } } }
            """);

        // act
        var plan = CombineLookupWithProducer(schema, lookupPlan, producerPlan, unqualifiedMap);
        var candidate = roundTrip ? RoundTrip(schema, plan) : plan;

        // assert
        var group = Assert.Single(GetNestedRepresentations(schema, candidate, out _));
        MatchScopedRepresentations(group.Value, ",\"averagePrice\":13", ",\"averagePrice\":37");
    }

    [Fact]
    public void Plan_Should_RejectUnresolvedBinding_When_UnrelatedUnaliasedSelectionExists()
    {
        // arrange
        var schema = ComposeSchema(NestedConsumerSchema, NestedProducerSchema);
        var lookupPlan = PlanOperation(schema, "{ products { categoryUsd } }");
        var producerPlan = PlanOperation(schema,
            """{ products { upc category { averagePrice(currency: "EUR") } } }""");

        // act
        var error = Record.Exception(
            () => CombineLookupWithProducer(schema, lookupPlan, producerPlan));

        // assert
        Assert.IsType<InvalidOperationException>(error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Plan_Should_KeepScopedReads_When_DeferIsFullyAbsorbed(bool roundTrip)
    {
        // arrange
        var schema = ComposeSchema(NestedConsumerSchema, NestedProducerSchema);
        var plan = PlanOperation(schema,
            "{ products { categoryUsd categoryEur ... @defer { upc } } }");

        // act
        var candidate = roundTrip ? RoundTrip(schema, plan) : plan;
        var groups = GetNestedRepresentations(schema, candidate, out _);

        // assert
        Assert.Empty(candidate.DeliveryGroups);
        Assert.Empty(candidate.IncrementalPlans);
        MatchNestedRepresentations(
            groups.Single(t => t.Key.SequenceEqual(["categoryUsd"])).Value, 13, 37);
        MatchNestedRepresentations(
            groups.Single(t => t.Key.SequenceEqual(["categoryEur"])).Value, 71, 97);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Plan_Should_PreserveOrdinaryRequirementRead_When_NoDeferIsPresent(bool roundTrip)
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: a
            type Query { profile: Profile }
            type Profile { id: ID! @shareable details: Details }
            type Details { name(short: Boolean!): String }
            """,
            """
            # name: b
            type Query { profileById(id: ID!): Profile @lookup @internal }
            type Profile {
              id: ID! @shareable
              display(value: String @require(field: "details.name(short: true)")): String
            }
            """);
        var plan = PlanOperation(schema, "{ profile { details { name(short: false) } display } }");
        var candidate = roundTrip ? RoundTrip(schema, plan) : plan;
        var producer = candidate.AllNodes.OfType<OperationExecutionNode>()
            .Single(t => t.SchemaName == "a");
        var consumer = candidate.AllNodes.OfType<OperationExecutionNode>()
            .Single(t => t.SchemaName == "b");
        var payload = """
            {"data":{"profile":{"id":"p1","details":{"name":"long","fusion__requirement_name_0":"short"}}}}
            """u8.ToArray();
        using var arena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(
            arena, schema, DefaultErrorHandler.Default, candidate.Operation,
            ErrorHandlingMode.Propagate,
            includeFlags: default, deferFlags: default, pathSegmentLocalPoolCapacity: 16);
        var document = SourceResultDocument.Parse(sourceArena, payload, payload.Length);
        Assert.True(store.AddPartialResults(SelectionPath.Root,
            [new SourceSchemaResult(CompactPath.Root, document)],
            producer.ResultSelectionSet, containsErrors: false));

        // act
        var values = store.CreateVariableValueSets(consumer.Target, [], consumer.Requirements);
        using var json = JsonDocument.Parse(values.Single().Values.AsSequence());

        // assert
        Assert.Equal("long", json.RootElement.GetProperty("__fusion_2_value").GetString());
    }

    private static OperationPlan CombineLookupWithProducer(
        FusionSchemaDefinition schema,
        OperationPlan lookupPlan,
        OperationPlan producerPlan,
        HotChocolate.Fusion.Language.IValueSelectionNode? nestedMap = null)
    {
        var lookup = lookupPlan.AllNodes.OfType<ApolloOperationExecutionNode>().Single();
        var producer = producerPlan.AllNodes.OfType<OperationExecutionNode>().Single();
        var operation = producerPlan.Operation;
        var requirements = lookup.Requirements.ToArray()
            .Select(r => nestedMap is not null
                && r.Map.ToString().Contains("averagePrice", StringComparison.Ordinal)
                ? r with { Map = nestedMap }
                : r)
            .Select(r => r.BindIfSupported(operation, lookup.Lookup.EntityTypeName))
            .ToArray();
        var consumer = ApolloOperationExecutionNode.CreateFromParser(
            producer.Id + 1, lookup.Lookup.Operation, lookup.Lookup.EntityTypeName,
            lookup.SchemaName,
            lookup.Target, requirements, [], lookup.ResultSelectionSet, [], [], false, schema);
        return OperationPlan.Create(operation, [producer, consumer], [producer, consumer], [], [],
            PolicyPlan.Empty, searchSpace: 0, expandedNodes: 0);
    }

    private static void MatchScopedRepresentations(string representations, string retail, string wholesale)
        => representations.MatchInlineSnapshot(
            $$"""
            [{"__typename":"Product","category":{"__typename":"RetailCategory"{{retail}}},"upc":"p1"},
            {"__typename":"Product","category":{"__typename":"WholesaleCategory"{{wholesale}}},"upc":"p2"}]
            """.ReplaceLineEndings(""));

    private static string WithCategoryTypes(string schema, string external)
        => schema.Replace($"type Category{external}", "interface Category", StringComparison.Ordinal)
            + $$"""

                type RetailCategory implements Category{{external}} {
                  averagePrice(currency: String!): Int!
                }

                type WholesaleCategory implements Category{{external}} {
                  averagePrice(currency: String!): Int!
                }
                """;

    private static Dictionary<string[], string> GetNestedRepresentations(
        FusionSchemaDefinition schema,
        OperationPlan plan,
        out string data)
        => GetRepresentations(schema, plan, CreateNestedProduct, out data);

    private static void MatchNestedRepresentations(string representations, int firstPrice, int secondPrice)
        => representations.MatchInlineSnapshot(
            $$"""
            [{"__typename":"Product","category":{"averagePrice":{{firstPrice}}},"upc":"p1"},
            {"__typename":"Product","category":{"averagePrice":{{secondPrice}}},"upc":"p2"}]
            """.ReplaceLineEndings(""));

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
        => GetRepresentations(schema, plan, CreateProduct, out _);

    private static Dictionary<string[], string> GetRepresentations(
        FusionSchemaDefinition schema,
        OperationPlan plan,
        Func<FieldNode[], int, Dictionary<string, object>> createProduct,
        out string data)
    {
        using var arena = new MemoryArena();
        using var sourceArena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(
            arena, schema, DefaultErrorHandler.Default, plan.Operation, ErrorHandlingMode.Propagate,
            includeFlags: default, deferFlags: default, pathSegmentLocalPoolCapacity: 16);

        var producer = plan.AllNodes.OfType<OperationExecutionNode>().Single(t => t.SchemaName == "b");
        var products = GetFields(producer.Operation).Single(t => t.Name.Value == "products");
        var fields = products.SelectionSet!.Selections.OfType<FieldNode>().ToArray();
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            data = new Dictionary<string, object>
            {
                [ResponseKey(products)] = new[] { createProduct(fields, 1), createProduct(fields, 2) }
            }
        });
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"Plan {plan.Id}: {Encoding.UTF8.GetString(producer.Operation.Value.Span)}");
        TestContext.Current.TestOutputHelper?.WriteLine(Encoding.UTF8.GetString(payload));
        var document = SourceResultDocument.Parse(sourceArena, payload, payload.Length);
        Assert.True(store.AddPartialResults(SelectionPath.Root,
            [new SourceSchemaResult(CompactPath.Root, document)],
            producer.ResultSelectionSet, containsErrors: false));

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

        using var buffer = new PooledArrayWriter();
        store.Result.WriteDataTo(new JsonWriter(buffer, new JsonWriterOptions { Indented = false }));
        data = Encoding.UTF8.GetString(buffer.WrittenSpan);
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
            var emitted = JsonSerializer.Serialize(values);
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"Lookup: {Encoding.UTF8.GetString(lookup.Operation.Value.Span)}\nRepresentations: {emitted}");
            groups.Add(consumers, emitted);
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

    private static string ResponseKey(FieldNode field) => field.Alias?.Value ?? field.Name.Value;

    private static Dictionary<string, object> CreateNestedProduct(FieldNode[] fields, int product)
        => fields.ToDictionary(
            ResponseKey,
            field => (object)(field.Name.Value switch
            {
                "upc" => $"p{product}",
                "__typename" => "Product",
                "category" => CreateCategory(field.SelectionSet!, product),
                _ => throw new InvalidOperationException(field.ToString())
            }));

    private static Dictionary<string, object> CreateCategory(SelectionSetNode selections, int product)
    {
        var type = product == 1 ? "RetailCategory" : "WholesaleCategory";
        var fields = new Dictionary<string, object>(StringComparer.Ordinal);
        AddSelections(selections);
        return fields;

        void AddSelections(SelectionSetNode set)
        {
            foreach (var selection in set.Selections)
            {
                switch (selection)
                {
                    case InlineFragmentNode fragment:
                        switch (fragment.TypeCondition?.Name.Value)
                        {
                            case null or "Category":
                            case "RetailCategory" when type == "RetailCategory":
                            case "WholesaleCategory" when type == "WholesaleCategory":
                                AddSelections(fragment.SelectionSet);
                                break;
                            case "RetailCategory" or "WholesaleCategory":
                                break;
                            default:
                                throw new InvalidOperationException(fragment.ToString());
                        }
                        break;

                    case FieldNode { Name.Value: "__typename", Arguments.Count: 0 } field:
                        fields[ResponseKey(field)] = type;
                        break;

                    case FieldNode { Name.Value: "averagePrice" } field:
                        fields[ResponseKey(field)] = (field.Arguments.Single(), product) switch
                        {
                            ({ Name.Value: "currency", Value: StringValueNode { Value: "USD" } }, 1) => 13,
                            ({ Name.Value: "currency", Value: StringValueNode { Value: "USD" } }, 2) => 37,
                            ({ Name.Value: "currency", Value: StringValueNode { Value: "EUR" } }, 1) => 71,
                            ({ Name.Value: "currency", Value: StringValueNode { Value: "EUR" } }, 2) => 97,
                            _ => throw new InvalidOperationException(field.ToString())
                        };
                        break;

                    default:
                        throw new InvalidOperationException(selection.ToString());
                }
            }
        }
    }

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

    private const string NestedConsumerSchema =
        """
        # name: a
        extend schema
          @link(url: "https://specs.apollo.dev/federation/v2.11", import: ["@key", "@external", "@requires"])

        type Product @key(fields: "upc") {
          upc: ID!
          category: Category! @external
          categoryUsd: Int! @requires(fields: "category { averagePrice(currency: \"USD\") }")
          categoryEur: Int! @requires(fields: "category { averagePrice(currency: \"EUR\") }")
          categoryUsdAgain: Int! @requires(fields: "category { averagePrice(currency: \"USD\") }")
        }

        type Category @external {
          averagePrice(currency: String!): Int!
        }
        """;

    private const string NestedProducerSchema =
        """
        # name: b
        extend schema
          @link(url: "https://specs.apollo.dev/federation/v2.11", import: ["@key"])

        type Query {
          products: [Product!]!
        }

        type Product @key(fields: "upc") {
          upc: ID!
          category: Category!
        }

        type Category {
          averagePrice(currency: String!): Int!
        }
        """;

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
