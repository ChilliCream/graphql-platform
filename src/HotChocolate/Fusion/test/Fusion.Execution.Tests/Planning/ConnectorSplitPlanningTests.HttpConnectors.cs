namespace HotChocolate.Fusion.Planning;

// This part holds only the tests whose plans contain connector steps. Nitro Router builds
// shadow this file with their own version, because their connector steps are Nitro nodes.
public sealed partial class ConnectorSplitPlanningTests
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
    public void Plan_Should_ResolveNameThroughLookup_When_MapFieldProvidesKeyFromRouterContext()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: crm
            schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                query: Query
            }

            type Query {
                viewer: User @map(selection: "{ id: $context.userId }")
                userById(id: ID!): User
                    @lookup
                    @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
            }

            type User {
                id: ID!
                name: String
            }

            input RouterContext @routerContext {
                userId: ID! @fromRouterContext(path: "$.http.request.headers.'x-user-id'")
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              viewer {
                id
                name
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }
}
