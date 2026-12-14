using System.Text;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Nodes.Serialization;
using HotChocolate.Fusion.Policies;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using Microsoft.Extensions.ObjectPool;

namespace HotChocolate.Fusion.Planning;

public sealed class DeferredProjectedRequirementTests : FusionTestBase
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Plan_Should_ReuseParent_When_DeferredRequirementProjectsList(bool deferred)
    {
        // arrange
        var schema = ComposeUsers("addresses[zip]", "addresses: [Address!]!");
        var query = deferred ? "{ user { id ... @defer { summary } } }" : "{ user { id summary } }";

        // act
        var (fresh, parsed) = PlanAndParse(schema, query);

        // assert
        foreach (var plan in new[] { fresh, parsed })
        {
            var incremental = deferred ? plan.IncrementalPlans.Single() : null;
            var nodes = plan.AllNodes.Concat(incremental?.AllNodes ?? []).OfType<OperationExecutionNode>().ToArray();
            var producer = nodes.Single(n => n.SchemaName == "a");
            var consumer = nodes.Single(n => n.SchemaName == "b");
            var id = consumer.GetRequirementsArray().Single(r => r.Map.ToString() == "id");
            var zip = consumer.GetRequirementsArray().Single(r => r.Map.ToString() == "addresses[zip]");
            var consumerDocument = ReadDocument(consumer);

            var expectedEdges = deferred ? $"b local:  parent: {producer.Id}" : $"b local: {producer.Id} parent: ";
            nodes.Select(DescribeEdges).MatchInlineSnapshots(["a local:  parent: ", expectedEdges]);
            ReadDocument(producer).SelectionSet.ToString(false).MatchInlineSnapshot("{ user { id addresses { zip } } }");
            consumerDocument.SelectionSet.ToString(false).MatchInlineSnapshot(
                $$"""{ userById(id: ${{id.Key}}) { summary(zip: ${{zip.Key}}) } }""");
            consumerDocument.VariableDefinitions.Select(v => v.ToString(false)).Order(StringComparer.Ordinal)
                .MatchInlineSnapshots(new[] { $"${id.Key}: ID!", $"${zip.Key}: [String!]!" }.Order(StringComparer.Ordinal).ToArray());
            plan.Operation.Definition.SelectionSet.ToString(false).MatchInlineSnapshot(deferred
                ? "{ user { id id @fusion__requirement addresses @fusion__requirement { zip @fusion__requirement } } }"
                : "{ user { id id @fusion__requirement summary addresses @fusion__requirement { zip @fusion__requirement } } }");
            new[] { DescribeRead(id), DescribeRead(zip) }.MatchInlineSnapshots(
                ["ID! at $.user: id => { id }", "[String!]! at $.user: addresses[zip] => { addresses { zip } }"]);

            if (incremental is not null)
            {
                Assert.Equal((producer.Id, "$.user"), (incremental.ParentNodeId, incremental.DeliveryGroups.Single().Path?.ToString()));
                Assert.Equal(new[] { DescribeRead(id), DescribeRead(zip) }, new[] { id, zip }.Select(
                    r => DescribeRead(incremental.Requirements.Single(import => import.Key == r.Key))));
                incremental.Operation.Definition.SelectionSet.ToString(false).MatchInlineSnapshot(
                    "{ user { summary id @fusion__requirement addresses @fusion__requirement { zip @fusion__requirement } } }");
            }
        }
    }

    [Theory]
    [InlineData("{ other: user { addresses(kind: \"read\") { zip } } user { id ... @defer { summary } } }",
        "{ other: user { addresses(kind: \"read\") { zip } } user { id addresses(kind: \"read\") { zip } } }")]
    [InlineData("{ user { id client: addresses(kind: \"client\") { zip } ... @defer { summary } } }",
        "{ user { id client: addresses(kind: \"client\") { zip } addresses(kind: \"read\") { zip } } }")]
    public void Plan_Should_KeepSeparateReads_When_ProjectedReadSharesFieldNames(string query, string expectedProducer)
    {
        // arrange
        var schema = ComposeUsers("addresses(kind: \"read\")[zip]", "addresses(kind: String): [Address!]!");

        // act
        var (fresh, parsed) = PlanAndParse(schema, query);

        // assert
        foreach (var plan in new[] { fresh, parsed })
        {
            var producer = plan.AllNodes.OfType<OperationExecutionNode>().Single();
            var incremental = plan.IncrementalPlans.Single();
            var consumer = incremental.AllNodes.OfType<OperationExecutionNode>().Single();
            var requirement = consumer.GetRequirementsArray().Single(r => r.Type.ToString() == "[String!]!");

            ReadDocument(producer).SelectionSet.ToString(false).MatchInlineSnapshot(expectedProducer);
            new[] { producer, consumer }.Select(DescribeEdges).MatchInlineSnapshots(
                ["a local:  parent: ", $"b local:  parent: {producer.Id}"]);
            DescribeRead(requirement).MatchInlineSnapshot("""[String!]! at $.user: addresses(kind: "read")[zip] => { addresses(kind: "read") { zip } }""");
            Assert.Equal(DescribeRead(requirement), DescribeRead(incremental.Requirements.Single(r => r.Key == requirement.Key)));
        }
    }

    [Fact]
    public void Plan_Should_KeepLocalProvider_When_ProjectedReadSharesDeferredOutput()
    {
        // arrange
        var schema = ComposeUsers("addresses(kind: \"read\")[zip]", "addresses(kind: String): [Address!]!");
        const string query = """{ user { id ... @defer { addresses(kind: "read") { active } summary } } }""";

        // act
        var (fresh, parsed) = PlanAndParse(schema, query);

        // assert
        foreach (var plan in new[] { fresh, parsed })
        {
            var root = plan.AllNodes.OfType<OperationExecutionNode>().Single();
            var incremental = plan.IncrementalPlans.Single();
            var provider = incremental.AllNodes.OfType<OperationExecutionNode>().Single(n => n.SchemaName == "a");
            var consumer = incremental.AllNodes.OfType<OperationExecutionNode>().Single(n => n.SchemaName == "b");

            new[] { root, provider, consumer }.Select(DescribeEdges).MatchInlineSnapshots(
                ["a local:  parent: ", "a local:  parent: ", $"b local: {provider.Id} parent: "]);
            new[] { root, provider, consumer }.Select(n => ReadDocument(n).SelectionSet.ToString(false)).MatchInlineSnapshots(
            [
                "{ user { id } }",
                """{ user { addresses(kind: "read") { active zip } id } }""",
                "{ userById(id: $__fusion_1_id) { summary(zip: $__fusion_2_zip) } }"
            ]);
            incremental.Operation.Definition.SelectionSet.ToString(false).MatchInlineSnapshot(
                """{ user { summary addresses(kind: "read") { active } addresses(kind: "read") @fusion__requirement { zip @fusion__requirement } id @fusion__requirement } }""");
            Assert.Empty(incremental.Requirements);
        }
    }

    [Theory]
    [InlineData("id: active")]
    [InlineData("id")]
    public void Plan_Should_KeepLocalProvider_When_ProjectedLeafMatchesLookupKey(string clientLeaf)
    {
        // arrange
        var schema = ComposeUsers("addresses[id]", "addresses: [Address!]!");
        var query = $$"""{ user { id ... @defer { other: addresses { {{clientLeaf}} } summary } } }""";

        // act
        var (fresh, parsed) = PlanAndParse(schema, query);

        // assert
        foreach (var plan in new[] { fresh, parsed })
        {
            var root = plan.AllNodes.OfType<OperationExecutionNode>().Single();
            var incremental = plan.IncrementalPlans.Single();
            var nodes = incremental.AllNodes.OfType<OperationExecutionNode>().ToArray();
            var consumer = nodes.Single(n => n.SchemaName == "b");
            var id = consumer.GetRequirementsArray().Single(r => r.Map.ToString() == "id");
            var projection = consumer.GetRequirementsArray().Single(r => r.Map.ToString() == "addresses[id]");

            nodes.Prepend(root).Select(DescribeEdges).MatchInlineSnapshots(
                ["a local:  parent: ", "a local:  parent: ", "b local: 1 parent: "]);
            nodes.Prepend(root).Select(n => ReadDocument(n).SelectionSet.ToString(false)).MatchInlineSnapshots(
            [
                "{ user { id } }",
                $$"""{ user { other: addresses { {{clientLeaf}} } id addresses { id } } }""",
                $$"""{ userById(id: ${{id.Key}}) { summary(zip: ${{projection.Key}}) } }"""
            ]);
            incremental.Operation.Definition.SelectionSet.ToString(false).MatchInlineSnapshot(
                $$"""{ user { summary other: addresses { {{clientLeaf}} } id @fusion__requirement addresses @fusion__requirement { id @fusion__requirement } } }""");
            new[] { DescribeRead(id), DescribeRead(projection) }.MatchInlineSnapshots(
                ["ID! at $.user: id => { id }", "[String!]! at $.user: addresses[id] => { addresses { id } }"]);
            Assert.Empty(incremental.Requirements);
        }
    }

    [Theory]
    [InlineData("id", "id", "summary", null)]
    [InlineData("id", "id", "addresses { active } summary", "{ me { user { addresses { active id } id } } }")]
    [InlineData("zip", "id addresses { zip }", "... on User { other: addresses { id: active } } summary",
        "{ me { user { other: addresses { id: active } id addresses { zip } } } }")]
    public void Plan_Should_ImportCompleteSnapshot_When_ProjectedReadNeedsEnclosingContext(
        string leaf,
        string initial,
        string deferred,
        string? localFetch)
    {
        // arrange
        var schema = ComposeSchema(
            """
            type Query { me: Account }
            type Account @context(name: "account") { currency: String! @shareable user: User }
            type User @key(fields: "id") { id: ID! addresses: [Address!]! }
            type Address { id: String! zip: String! active: Boolean! }
            """,
            $$"""
            type Query { userById(id: ID!): User @lookup @internal account: Account @internal }
            type Account @context(name: "account") { currency: String! @shareable }
            type User @key(fields: "id") {
              id: ID!
              summary(zip: [String!]! @require(field: "addresses[{{leaf}}]") currency: String! @require(field: "$account.currency")): String
            }
            """);
        var query = $$"""{ me { user { {{initial}} ... @defer { {{deferred}} } } } }""";

        // act
        var (fresh, parsed) = PlanAndParse(schema, query);

        // assert
        foreach (var plan in new[] { fresh, parsed })
        {
            var root = plan.AllNodes.OfType<OperationExecutionNode>().Single();
            var incremental = plan.IncrementalPlans.Single();
            var nodes = incremental.AllNodes.OfType<OperationExecutionNode>().ToArray();
            var consumer = nodes.Single(n => n.SchemaName == "b");
            var id = consumer.GetRequirementsArray().Single(r => r.Map.ToString() == "id");
            var projection = consumer.GetRequirementsArray().Single(r => r.Map.ToString() == $"addresses[{leaf}]");
            var currency = consumer.GetRequirementsArray().Single(r => r.Map.ToString() == "$account.currency");
            var userById = $"{{ userById(id: ${id.Key}) {{ summary(zip: ${projection.Key}, currency: ${currency.Key}) }} }}";
            var expectedRoot = $"{{ me {{ user {{ id addresses {{ {leaf} }} }} currency }} }}";

            nodes.Prepend(root).Select(DescribeEdges).MatchInlineSnapshots(localFetch is null
                ? ["a local:  parent: ", $"b local:  parent: {root.Id}"]
                : ["a local:  parent: ", "a local:  parent: ", $"b local:  parent: {root.Id}"]);
            nodes.Prepend(root).Select(n => ReadDocument(n).SelectionSet.ToString(false)).MatchInlineSnapshots(localFetch is null
                ? [expectedRoot, userById]
                : [expectedRoot, localFetch, userById]);
            ReadDocument(consumer).VariableDefinitions.Select(v => v.ToString(false)).Order(StringComparer.Ordinal)
                .MatchInlineSnapshots(new[] { $"${id.Key}: ID!", $"${projection.Key}: [String!]!", $"${currency.Key}: String!" }
                    .Order(StringComparer.Ordinal).ToArray());
            var requirements = new[] { id, projection, currency };
            requirements.Select(DescribeRead).MatchInlineSnapshots(
            [
                "ID! at $.me.user: id => { id }",
                $"[String!]! at $.me.user: addresses[{leaf}] => {{ addresses {{ {leaf} }} }}",
                "String! at $.me.user: $account.currency => $.me { currency }"
            ]);
            Assert.Equal(requirements.Select(DescribeRead), requirements.Select(
                r => DescribeRead(incremental.Requirements.Single(import => import.Key == r.Key))));
        }
    }

    private static FusionSchemaDefinition ComposeUsers(string map, string addresses)
        => ComposeSchema(
            $$"""
            type Query { user: User }
            type User @key(fields: "id") { id: ID! {{addresses}} }
            type Address { id: String! zip: String! active: Boolean! enabled: Boolean! }
            """,
            $$"""
            type Query { userById(id: ID!): User @lookup @internal }
            type User @key(fields: "id") { id: ID! summary(zip: [String!]! @require(field: {{new StringValueNode(map)}})): String }
            """);

    private static (OperationPlan Fresh, OperationPlan Parsed) PlanAndParse(FusionSchemaDefinition schema, string query)
    {
        var plan = PlanOperation(schema, query);
        var formatter = new JsonOperationPlanFormatter();
        var compiler = new OperationCompiler(schema, new DefaultObjectPoolProvider().CreateFieldMapPool());
        var parser = new JsonOperationPlanParser(compiler, TestPolicyResolver.Create());
        var json = formatter.Format(plan);
        var parsed = parser.Parse(Encoding.UTF8.GetBytes(json));
        formatter.Format(parsed).MatchInlineSnapshot(json);
        return (plan, parsed);
    }

    private static string DescribeEdges(OperationExecutionNode node)
        => $"{node.SchemaName} local: {string.Join(',', node.Dependencies.ToArray().Select(n => n.Id))} parent: {string.Join(',', node.ParentDependencies.ToArray())}";

    private static string DescribeRead(OperationRequirement requirement)
    {
        var read = requirement.ContextRoots.IsEmpty
            ? requirement.ReadBindings?.ToString(false)
            : $"{requirement.ContextRoots.Single().Path} {requirement.ContextReadBindings.Single()?.ToString(false)}";
        return $"{requirement.Type} at {requirement.Path}: {requirement.Map} => {read}";
    }

    private static OperationDefinitionNode ReadDocument(OperationExecutionNode node)
        => Utf8GraphQLParser.Parse(node.Operation.Value.Span).Definitions.OfType<OperationDefinitionNode>().Single();
}
