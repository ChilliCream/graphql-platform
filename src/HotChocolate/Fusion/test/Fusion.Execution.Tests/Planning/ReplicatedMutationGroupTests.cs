using System.Text;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Options;
using HotChocolate.Fusion.Planning.Partitioners;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Planning;

public class ReplicatedMutationGroupTests : FusionTestBase
{
    private const string GroupSourceSchema = """
        type Query {
          ready: Boolean @map(selection: "$(true)")
        }
        type Mutation {
          user: UserMutation! @map(selection: "{}")
        }
        type UserMutation {
          label(value: String!): String @map(selection: "$args.value")
          create(id: ID!): Order @http(method: POST, route: "https://upstream.test/orders/{$args.id}", selection: "{ id }")
        }
        type Order {
          id: ID!
        }
        """;

    private const string MixedOperation =
        """mutation { account: user { caption: label(value: "included") create(id: "1") { id } } }""";

    [Fact]
    public void Plan_Should_KeepBothOwners_When_MutationGroupMixesMapAndHttp()
    {
        // arrange
        var schema = FusionSchemaDefinition.Create(ComposeGroupSchema(GroupSourceSchema));

        // act
        var plan = PlanOperation(schema, MixedOperation);

        // assert
        Assert.Equal(2, plan.AllNodes.Length);
        DescribeRoots(plan).MatchInlineSnapshots([
            """crm_UserMutation_label_0: mutation { account: user { caption: label(value: "included") } }""",
            """crm_UserMutation_create_0: mutation { account: user { create(id: "1") { id } } }"""]);
    }

    [Fact]
    public void Plan_Should_NotExploreTheOtherConnector_When_MutationGroupIsPartitioned()
    {
        // arrange
        var schema = FusionSchemaDefinition.Create(ComposeGroupSchema(GroupSourceSchema));

        // act
        var plan = PlanOperation(schema, MixedOperation);

        // assert
        Assert.Equal((1, 1), (plan.SearchSpace, plan.ExpandedNodes));
    }

    [Theory]
    [InlineData("""mutation { account: user { caption: label(value: "included") } }""", "crm_UserMutation_label_0")]
    [InlineData("""mutation { account: user { create(id: "1") { id } } }""", "crm_UserMutation_create_0")]
    public void Plan_Should_UseOneOwner_When_MutationGroupSelectsOneChild(string operation, string owner)
    {
        // arrange
        var schema = FusionSchemaDefinition.Create(ComposeGroupSchema(GroupSourceSchema));

        // act
        var plan = PlanOperation(schema, operation);

        // assert
        Assert.Equal(owner, Assert.Single(plan.AllNodes).SchemaName);
    }

    [Fact]
    public void Plan_Should_KeepConditionsAndTypename_When_MutationGroupHasConditionalChildren()
    {
        // arrange
        var schema = FusionSchemaDefinition.Create(ComposeGroupSchema(GroupSourceSchema));
        const string operation = """
            mutation($map: Boolean!, $post: Boolean!, $group: Boolean!) {
              ... @include(if: $group) {
                account: user {
                  kind: __typename
                  caption: label(value: "included") @include(if: $map)
                  ... @skip(if: $post) {
                    create(id: "1") { id }
                  }
                }
              }
            }
            """;

        // act
        var plan = PlanOperation(schema, operation);

        // assert
        Assert.All(plan.AllNodes, node => Assert.Equal(
            [new ExecutionNodeCondition { VariableName = "group", PassingValue = true }],
            node.Conditions.ToArray()));
        DescribeRoots(plan).MatchInlineSnapshots([
            """crm_UserMutation_label_0: mutation($map: Boolean!) { account: user { kind: __typename caption: label(value: "included") @include(if: $map) } }""",
            """crm_UserMutation_create_0: mutation($post: Boolean!) { account: user { create(id: "1") @skip(if: $post) { id } } }"""]);
    }

    [Fact]
    public void Plan_Should_KeepPartitionsInOneSerialSpan_When_MutationGroupIsBetweenOtherRoots()
    {
        // arrange
        var schema = FusionSchemaDefinition.Create(ComposeGroupSchema(GroupSourceSchema));
        const string operation = """
            mutation {
              before: user { create(id: "0") { id } }
              account: user { caption: label(value: "included") create(id: "1") { id } }
              after: user { create(id: "2") { id } }
            }
            """;

        // act
        var plan = PlanOperation(schema, operation);

        // assert
        Assert.Equal(4, plan.AllNodes.Length);
        DescribeRoots(plan).MatchInlineSnapshots([
            """crm_UserMutation_create_0: mutation { before: user { create(id: "0") { id } } }""",
            """crm_UserMutation_label_0: mutation { account: user { caption: label(value: "included") } }""",
            """crm_UserMutation_create_0: mutation { account: user { create(id: "1") { id } } }""",
            """crm_UserMutation_create_0: mutation { after: user { create(id: "2") { id } } }"""]);
    }

    [Fact]
    public void Plan_Should_KeepRootOrder_When_GroupAndFollowingRootShareACondition()
    {
        // arrange
        var schema = FusionSchemaDefinition.Create(ComposeGroupSchema(GroupSourceSchema));
        const string operation = """
            mutation($run: Boolean!) {
              ... @include(if: $run) {
                account: user { caption: label(value: "included") create(id: "1") { id } }
                after: user { create(id: "2") { id } }
              }
            }
            """;

        // act
        var plan = PlanOperation(schema, operation);

        // assert
        Assert.All(plan.AllNodes, node => Assert.Equal(
            [new ExecutionNodeCondition { VariableName = "run", PassingValue = true }],
            node.Conditions.ToArray()));
        DescribeRoots(plan).MatchInlineSnapshots([
            """crm_UserMutation_label_0: mutation { account: user { caption: label(value: "included") } }""",
            """crm_UserMutation_create_0: mutation { account: user { create(id: "1") { id } } }""",
            """crm_UserMutation_create_0: mutation { after: user { create(id: "2") { id } } }"""]);
    }

    [Fact]
    public void Plan_Should_KeepBothOwners_When_AttachmentsAreUnderAnotherReplicatedWrapper()
    {
        // arrange
        var schema = FusionSchemaDefinition.Create(ComposeGroupSchema(GroupSourceSchema.Replace(
            "type UserMutation {",
            "type UserMutation { actions: Actions! @map(selection: \"{}\") } type Actions {",
            StringComparison.Ordinal)));
        const string operation = """
            mutation { account: user { ops: actions { caption: label(value: "included") create(id: "1") { id } } } }
            """;

        // act
        var plan = PlanOperation(schema, operation);

        // assert
        DescribeRoots(plan).MatchInlineSnapshots([
            """crm_Actions_label_0: mutation { account: user { ops: actions { caption: label(value: "included") } } }""",
            """crm_Actions_create_0: mutation { account: user { ops: actions { create(id: "1") { id } } } }"""]);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Plan_Should_NotSplit_When_ConnectorDirectivesMoveToRootWithUnchangedLabels(bool moveMap, bool moveHttp)
    {
        // arrange
        var document = ComposeGroupSchema(GroupSourceSchema);
        var mutation = document.Definitions.OfType<ObjectTypeDefinitionNode>().Single(t => t.Name.Value == "Mutation");
        var userMutation = document.Definitions.OfType<ObjectTypeDefinitionNode>()
            .Single(t => t.Name.Value == "UserMutation");
        var moved = userMutation.Fields.SelectMany(t => t.Directives).Where(IsMoved).ToArray();
        var rootField = mutation.Fields.Single();
        var newMutation = mutation.WithFields([rootField.WithDirectives([.. rootField.Directives, .. moved])]);
        var newUserMutation = userMutation.WithFields(
            [.. userMutation.Fields.Select(t => t.WithDirectives([.. t.Directives.Where(d => !IsMoved(d))]))]);
        var schema = FusionSchemaDefinition.Create(document.WithDefinitions(
            [.. document.Definitions.Select(
                d => d == mutation ? newMutation : d == userMutation ? newUserMutation : d)]));

        // act
        var exception = Assert.Throws<InvalidOperationException>(() => PlanOperation(schema, MixedOperation));

        // assert
        Assert.Equal((moveMap ? 1 : 0) + (moveHttp ? 1 : 0), moved.Length);
        Assert.Equal("No possible plan was found.", exception.Message);

        bool IsMoved(DirectiveNode directive)
            => (moveMap && directive.Name.Value == "fusion__map")
                || (moveHttp && directive.Name.Value == "fusion__http");
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("ambiguous")]
    [InlineData("type-level")]
    [InlineData("unrelated")]
    public void Plan_Should_NotSplit_When_AttachmentDoesNotProveOwnership(string change)
    {
        // arrange
        var document = ComposeGroupSchema(GroupSourceSchema);
        var group = document.Definitions.OfType<ObjectTypeDefinitionNode>().Single(t => t.Name.Value == "UserMutation");
        var create = group.Fields.Single(t => t.Name.Value == "create");
        var http = create.Directives.Single(t => t.Name.Value == "fusion__http");
        var newCreate = create.WithDirectives([
            .. create.Directives.Where(d => d != http),
            .. change == "ambiguous" ? new[] { http, http } : []]);
        var newGroup = group.WithFields([.. group.Fields.Select(f => f == create ? newCreate : f)]);
        if (change == "type-level")
        {
            newGroup = newGroup.WithDirectives([.. newGroup.Directives, http]);
        }

        var order = document.Definitions.OfType<ObjectTypeDefinitionNode>().Single(t => t.Name.Value == "Order");
        var id = order.Fields.Single();
        var newOrder = change == "unrelated" ? order.WithFields([id.WithDirectives([.. id.Directives, http])]) : order;
        var schema = FusionSchemaDefinition.Create(document.WithDefinitions(
            [.. document.Definitions.Select(d => d == group ? newGroup : d == order ? newOrder : d)]));

        // act
        var exception = Assert.Throws<InvalidOperationException>(() => PlanOperation(schema, MixedOperation));

        // assert
        Assert.Equal("No possible plan was found.", exception.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Plan_Should_RequireAttachmentOnSelectedSibling_When_MutationGroupHasZeroArgumentFields(bool moveHttp)
    {
        // arrange
        var source = GroupSourceSchema.Replace(
            "create(id: ID!): Order @http(method: POST, route: \"https://upstream.test/orders/{$args.id}\", selection: \"{ id }\")",
            "create: Order @http(method: POST, route: \"https://upstream.test/orders\", selection: \"{ id }\")",
            StringComparison.Ordinal);
        var document = ComposeGroupSchema(source);
        var group = document.Definitions.OfType<ObjectTypeDefinitionNode>().Single(t => t.Name.Value == "UserMutation");
        var create = group.Fields.Single(t => t.Name.Value == "create");
        var http = create.Directives.Single(t => t.Name.Value == "fusion__http");
        var withoutHttp = create.WithDirectives([.. create.Directives.Where(d => d != http)]);
        var sibling = (moveHttp ? create : withoutHttp).WithName(new NameNode("other"));
        var newGroup = group.WithFields(
            [.. group.Fields.Select(f => f == create && moveHttp ? withoutHttp : f), sibling]);
        var schema = FusionSchemaDefinition.Create(document.WithDefinitions(
            [.. document.Definitions.Select(d => d == group ? newGroup : d)]));
        const string operation = """mutation { account: user { caption: label(value: "included") create { id } } }""";

        // act
        OperationPlan? plan = null;
        var exception = Record.Exception(() => plan = PlanOperation(schema, operation));

        // assert
        if (moveHttp)
        {
            Assert.Equal("No possible plan was found.", Assert.IsType<InvalidOperationException>(exception).Message);
        }
        else
        {
            Assert.Null(exception);
            DescribeRoots(plan!).MatchInlineSnapshots([
                """crm_UserMutation_label_0: mutation { account: user { caption: label(value: "included") } }""",
                """crm_UserMutation_create_0: mutation { account: user { create { id } } }"""]);
        }
    }

    [Theory]
    [InlineData("origin", "other")]
    [InlineData("kind", "GraphQL")]
    public void Plan_Should_NotSplit_When_OwnerIsNotGeneratedFromTheSameOrigin(string argument, string value)
    {
        // arrange
        var document = ComposeGroupSchema(GroupSourceSchema);
        var sources = document.Definitions.OfType<EnumTypeDefinitionNode>()
            .Single(t => t.Name.Value == "fusion__Schema");
        var owner = sources.Values.Single(t => t.Name.Value == "CRM_USER_MUTATION_CREATE_0");
        var metadata = owner.Directives.Single();
        var replacement = owner.WithDirectives([metadata.WithArguments(
            [.. metadata.Arguments.Select(
                a => a.Name.Value == argument ? a.WithValue(new StringValueNode(value)) : a)])]);
        var newSources = sources.WithValues([.. sources.Values.Select(v => v == owner ? replacement : v)]);
        var schema = FusionSchemaDefinition.Create(document.WithDefinitions(
            [.. document.Definitions.Select(d => d == sources ? newSources : d)]));

        // act
        var exception = Assert.Throws<InvalidOperationException>(() => PlanOperation(schema, MixedOperation));

        // assert
        Assert.Equal("No possible plan was found.", exception.Message);
    }

    [Theory]
    [InlineData("reset { ok }", 2)]
    [InlineData("reset @include(if: $a) { ok }", 2)]
    [InlineData("reset @skip(if: $b) { ok }", 2)]
    [InlineData("ping { ok }", 1)]
    public void TryPartition_Should_NotAllocate_When_MutationRootHasOnlyGraphQLSources(
        string field, int sourceCount)
    {
        // arrange
        var schema = ComposeSchema(
            """
            type Query {
              ready: Boolean
            }
            type Mutation {
              reset: Status @shareable
              ping: Status
            }
            type Status {
              ok: Boolean @shareable
            }
            """,
            """
            type Query {
              alive: Boolean
            }
            type Mutation {
              reset: Status @shareable
            }
            type Status {
              ok: Boolean @shareable
            }
            """);
        var mutationType = schema.MutationType!;
        var selection = Utf8GraphQLParser.Syntax.ParseField(field);
        var index = new SelectionSetIndexBuilder(
            [],
            [],
            [],
            [],
            0);

        for (var i = 0; i < 100; i++)
        {
            ReplicatedMutationGroupPartitioner.TryPartition(
                schema, mutationType, selection, index, out _);
        }

        // act
        var before = GC.GetAllocatedBytesForCurrentThread();
        var partitioned = ReplicatedMutationGroupPartitioner.TryPartition(
            schema, mutationType, selection, index, out _);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // assert
        Assert.Equal(sourceCount, mutationType.Fields[selection.Name.Value].Sources.Count);
        Assert.False(partitioned);
        Assert.Equal(0, allocated);
    }

    private static IEnumerable<string> DescribeRoots(OperationPlan plan)
    {
        foreach (var root in plan.RootNodes.Cast<OperationExecutionNode>())
        {
            var document = Utf8GraphQLParser.Parse(Encoding.UTF8.GetString(root.Operation.Value.Span));
            var operation = document.Definitions.OfType<OperationDefinitionNode>().Single().WithName(null);
            yield return $"{root.SchemaName}: {operation.ToString(indented: false)}";
        }
    }

    private static DocumentNode ComposeGroupSchema(string schema)
    {
        var log = new CompositionLog();
        var composer = new SchemaComposer([new SourceSchemaText("crm", schema)], new SchemaComposerOptions(), log);
        var composed = composer.Compose();
        Assert.True(composed.IsSuccess, string.Join(Environment.NewLine, log));
        return composed.Value.ToSyntaxNode();
    }
}
