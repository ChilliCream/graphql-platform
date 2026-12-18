using System.Diagnostics;
using System.Text;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Types;

namespace HotChocolate.Fusion.Planning;

public sealed class ConnectorSplitPlanningTests(ITestOutputHelper output) : FusionTestBase
{
    [Fact]
    public void Plan_Should_OrderConnectors_When_FieldRequiresSiblingConnectorField()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: crm
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
            }

            type Query {
                userById(id: ID!): User
                    @lookup
                    @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
            }

            type User {
                id: ID!
                name: String
                orders(userId: ID! @require(field: "id")): [Order]
                    @http(
                        source: "crm"
                        route: "/users/{$args.userId}/orders"
                        selection: "items[{ id total: amount.value }]"
                    )
            }

            type Order {
                id: ID!
                total: Float
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              userById(id: "1") {
                name
                orders {
                  id
                  total
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ChainConnectors_When_RequirementComesFromThirdConnector()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: crm
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
            }

            type Query {
                userById(id: ID!): User
                    @lookup
                    @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
            }

            type User {
                id: ID!
                name: String
                accountId(userId: ID! @require(field: "id")): ID
                    @http(source: "crm", route: "/users/{$args.userId}/account", selection: "id")
                orders(accountId: ID! @require(field: "accountId")): [Order]
                    @http(
                        source: "crm"
                        route: "/accounts/{$args.accountId}/orders"
                        selection: "items[{ id }]"
                    )
            }

            type Order {
                id: ID!
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              userById(id: "1") {
                name
                orders {
                  id
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_Resolve_FieldReturningParentType()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: crm
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
            }

            type Query {
                userById(id: ID!): User
                    @lookup
                    @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
            }

            type User {
                id: ID!
                name: String
                manager(id: ID! @require(field: "id")): User
                    @http(
                        source: "crm"
                        route: "/users/{$args.id}/manager"
                        selection: "{ id name }"
                    )
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              userById(id: "1") {
                name
                manager {
                  name
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ResolveNameFromFriendsCall_When_FieldReturnsListOfParentType()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: crm
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
            }

            type Query {
                users: [User]
                    @http(source: "crm", route: "/users", selection: "items[{ id name }]")
                userById(id: ID!): User
                    @lookup
                    @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
            }

            type User {
                id: ID!
                name: String
                friends(id: ID! @require(field: "id")): [User]
                    @http(
                        source: "crm"
                        route: "/users/{$args.id}/friends"
                        selection: "items[{ id name }]"
                    )
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              users {
                friends {
                  name
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ResolveConnector_When_ConnectorSitsUnderGroupingField()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: crm
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
                mutation: Mutation
            }

            type Query {
                userById(id: ID!): User
                    @lookup
                    @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
            }

            type Mutation {
                user: UserMutations @map(selection: "{}")
            }

            type UserMutations {
                createOrder(userId: ID!): Order
                    @http(
                        source: "crm"
                        method: POST
                        route: "/users/{$args.userId}/orders"
                        selection: "{ id }"
                    )
            }

            type User {
                id: ID!
                name: String
            }

            type Order {
                id: ID!
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            mutation {
              user {
                createOrder(userId: "1") {
                  id
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_PickLookup_When_PerEntityAndBatchLookupExist()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: crm
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
            }

            type Query {
                userById(id: ID!): User
                    @lookup
                    @internal
                    @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
                usersById(ids: [ID!]! @is(field: "id")): [User]
                    @lookup
                    @batch
                    @internal
                    @http(source: "crm", route: "/users?ids={$args.ids}", selection: "items[{ id name }]")
            }

            type User {
                id: ID!
                name: String
            }
            """,
            """
            # name: social
            type Query {
                topUsers: [User]
            }

            type User @key(fields: "id") {
                id: ID!
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              topUsers {
                id
                name
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_UsePerEntityLookup_When_ItProvidesAFieldTheBatchLookupLacks()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: crm
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
            }

            type Query {
                userById(id: ID!): User
                    @lookup
                    @internal
                    @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name email }")
                usersById(ids: [ID!]! @is(field: "id")): [User]
                    @lookup
                    @batch
                    @internal
                    @http(source: "crm", route: "/users?ids={$args.ids}", selection: "items[{ id name }]")
            }

            type User {
                id: ID!
                name: String
                email: String
            }
            """,
            """
            # name: social
            type Query {
                topUsers: [User]
            }

            type User @key(fields: "id") {
                id: ID!
            }
            """);

        // act
        var plan = PlanOperation(schema, "{ topUsers { email } }");

        // assert
        plan.AllNodes.Select(n => n.SchemaName!).MatchInlineSnapshots(["social", "crm_Query_userById_0"]);
    }

    [Fact]
    public void Plan_Should_Report_PlanningTime_For_50_And_200_Connectors()
    {
        // arrange
        var schema50 = ComposeSchema(CreateConnectorSchema(50));
        var schema200 = ComposeSchema(CreateConnectorSchema(200));
        var operation = CreateOperationTouchingSixConnectors();

        // act
        var (plan50, elapsed50) = MeasurePlanning(schema50, operation);
        var (plan200, elapsed200) = MeasurePlanning(schema200, operation);

        // assert
        WriteTiming(50, plan50, elapsed50);
        WriteTiming(200, plan200, elapsed200);
        Assert.Equal(7, plan50.AllNodes.Length);
        Assert.Equal(7, plan200.AllNodes.Length);
    }

    private void WriteTiming(int connectorFieldCount, OperationPlan plan, TimeSpan elapsed)
        => output.WriteLine(
            $"{connectorFieldCount} connectors: {elapsed.TotalMilliseconds:F2} ms, "
            + $"search space {plan.SearchSpace}, expanded nodes {plan.ExpandedNodes}");

    private static (OperationPlan Plan, TimeSpan Elapsed) MeasurePlanning(
        FusionSchemaDefinition schema,
        string operation)
    {
        var stopwatch = Stopwatch.StartNew();
        var plan = PlanOperation(schema, operation);
        stopwatch.Stop();

        return (plan, stopwatch.Elapsed);
    }

    private static string CreateConnectorSchema(int connectorFieldCount)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# name: crm");
        sb.AppendLine("schema @httpSource(name: \"crm\", baseUrl: \"https://crm.example.com\") {");
        sb.AppendLine("    query: Query");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("type Query {");
        sb.AppendLine("    userById(id: ID!): User");
        sb.AppendLine("        @lookup");
        sb.AppendLine("        @http(source: \"crm\", route: \"/users/{$args.id}\", selection: \"{ id name }\")");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("type User {");
        sb.AppendLine("    id: ID!");
        sb.AppendLine("    name: String");

        for (var i = 0; i < connectorFieldCount; i++)
        {
            sb.AppendLine($"    field{i}(userId: ID! @require(field: \"id\")): String");
            sb.AppendLine(
                $"        @http(source: \"crm\", route: \"/users/{{$args.userId}}/field{i}\", selection: \"value\")");
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    private static string CreateOperationTouchingSixConnectors()
    {
        var sb = new StringBuilder();
        sb.AppendLine("{");
        sb.AppendLine("  userById(id: \"1\") {");
        sb.AppendLine("    name");

        for (var i = 0; i < 6; i++)
        {
            sb.AppendLine($"    field{i * 5}");
        }

        sb.AppendLine("  }");
        sb.AppendLine("}");
        return sb.ToString();
    }
}
