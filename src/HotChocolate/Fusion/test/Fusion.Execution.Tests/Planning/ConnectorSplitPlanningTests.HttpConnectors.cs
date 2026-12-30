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
            }

            type Query {
                userById(id: ID!): User
                    @lookup
                    @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
                user: UserQueries @map(selection: "{}")
            }

            type UserQueries {
                orders(userId: ID!): [Order]
                    @http(
                        source: "crm"
                        route: "/users/{$args.userId}/orders"
                        selection: "items[{ id }]"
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
            {
              user {
                orders(userId: "1") {
                  id
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReachChildConnector_When_RootMutationFieldIsHttpCall()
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
                createUser(name: String!): User
                    @http(
                        source: "crm"
                        method: POST
                        route: "/users"
                        body: "{ name: $args.name }"
                        selection: "{ id name }"
                    )
            }

            type User {
                id: ID!
                name: String
                stats: Stats
                    @http(source: "crm", route: "/stats", selection: "{ count }")
            }

            type Stats {
                count: Int
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            mutation {
              createUser(name: "a") {
                id
                stats {
                  count
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_PassArguments_When_ChildConnectorOfRootMutationFieldHasArguments()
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
                createUser(name: String!): User
                    @http(
                        source: "crm"
                        method: POST
                        route: "/users"
                        body: "{ name: $args.name }"
                        selection: "{ id name }"
                    )
            }

            type User {
                id: ID!
                name: String
                orders(first: Int!): [Order]
                    @http(
                        source: "crm"
                        route: "/orders?first={$args.first}"
                        selection: "items[{ id total }]"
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
            mutation {
              createUser(name: "a") {
                id
                orders(first: 5) {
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
    public void Plan_Should_WaitForRootStep_When_ChildConnectorRequiresKeyOfRootMutationResult()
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
                createUser(name: String!): User
                    @http(
                        source: "crm"
                        method: POST
                        route: "/users"
                        body: "{ name: $args.name }"
                        selection: "{ id name }"
                    )
            }

            type User {
                id: ID!
                name: String
                orders(userId: ID! @require(field: "id")): [Order]
                    @http(
                        source: "crm"
                        route: "/users/{$args.userId}/orders"
                        selection: "items[{ id total }]"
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
            mutation {
              createUser(name: "a") {
                id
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
    public void Plan_Should_SelectKeyInRootStep_When_ClientDoesNotSelectRequiredKey()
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
                createUser(name: String!): User
                    @http(
                        source: "crm"
                        method: POST
                        route: "/users"
                        body: "{ name: $args.name }"
                        selection: "{ id name }"
                    )
            }

            type User {
                id: ID!
                name: String
                orders(userId: ID! @require(field: "id")): [Order]
                    @http(
                        source: "crm"
                        route: "/users/{$args.userId}/orders"
                        selection: "items[{ id total }]"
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
            mutation {
              createUser(name: "a") {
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
    public void Plan_Should_PlanQueryStep_When_ChildConnectorBelowRootMutationFieldUsesPost()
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
                createUser(name: String!): User
                    @http(
                        source: "crm"
                        method: POST
                        route: "/users"
                        body: "{ name: $args.name }"
                        selection: "{ id name }"
                    )
            }

            type User {
                id: ID!
                name: String
                placeOrder(userId: ID! @require(field: "id"), sku: String!): Order
                    @http(
                        source: "crm"
                        method: POST
                        route: "/users/{$args.userId}/orders"
                        body: "{ sku: $args.sku }"
                        selection: "{ id total }"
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
            mutation {
              createUser(name: "a") {
                id
                placeOrder(sku: "s") {
                  id
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_ReachChildConnector_When_RootMutationFieldComesFromSourceSchema()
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
                stats: Stats
                    @http(source: "crm", route: "/stats", selection: "{ count }")
            }

            type Stats {
                count: Int
            }
            """,
            """
            # name: accounts
            type Query {
                accountById(id: ID!): User @lookup
            }

            type Mutation {
                createUser(name: String!): User
            }

            type User @key(fields: "id") {
                id: ID!
                name: String
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            mutation {
              createUser(name: "a") {
                id
                name
                stats {
                  count
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_WaitForRootStep_When_ChildConnectorRequiresKeyOfSourceSchemaResult()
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
                orders(userId: ID! @require(field: "id")): [Order]
                    @http(
                        source: "crm"
                        route: "/users/{$args.userId}/orders"
                        selection: "items[{ id total }]"
                    )
            }

            type Order {
                id: ID!
                total: Float
            }
            """,
            """
            # name: accounts
            type Query {
                accountById(id: ID!): User @lookup
            }

            type Mutation {
                createUser(name: String!): User
            }

            type User @key(fields: "id") {
                id: ID!
                name: String
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            mutation {
              createUser(name: "a") {
                id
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
    public void Plan_Should_ReachConnector_When_ConnectorSitsUnderHttpMutationField()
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
                ping: Int
                    @http(source: "crm", route: "/ping", selection: "value")
            }

            type Mutation {
                user: UserMutations
                    @http(source: "crm", method: POST, route: "/user", selection: "{ id }")
            }

            type UserMutations {
                id: ID!
                rename(id: ID! @require(field: "id"), name: String!): User
                    @http(
                        source: "crm"
                        method: PATCH
                        route: "/users/{$args.id}"
                        body: "{ name: $args.name }"
                        selection: "{ id name }"
                    )
                delete(id: ID! @require(field: "id")): Boolean
                    @http(
                        source: "crm"
                        method: DELETE
                        route: "/users/{$args.id}"
                        selection: "deleted"
                    )
            }

            type User {
                id: ID!
                name: String
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            mutation {
              user {
                rename(name: "x") {
                  id
                  name
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_PlanConnectorsAsParallelQuerySteps_When_BothSitUnderHttpMutationField()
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
                ping: Int
                    @http(source: "crm", route: "/ping", selection: "value")
            }

            type Mutation {
                user: UserMutations
                    @http(source: "crm", method: POST, route: "/user", selection: "{ id }")
            }

            type UserMutations {
                id: ID!
                rename(id: ID! @require(field: "id"), name: String!): User
                    @http(
                        source: "crm"
                        method: PATCH
                        route: "/users/{$args.id}"
                        body: "{ name: $args.name }"
                        selection: "{ id name }"
                    )
                delete(id: ID! @require(field: "id")): Boolean
                    @http(
                        source: "crm"
                        method: DELETE
                        route: "/users/{$args.id}"
                        selection: "deleted"
                    )
            }

            type User {
                id: ID!
                name: String
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            mutation {
              user {
                rename(name: "x") {
                  id
                  name
                }
                delete
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_PlanOneMutationStepPerRootField_When_RootFieldsReturnDifferentTypes()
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
                createUser(name: String!): User
                    @http(
                        source: "crm"
                        method: POST
                        route: "/users"
                        body: "{ name: $args.name }"
                        selection: "{ id name }"
                    )
                createTeam(name: String!): Team
                    @http(
                        source: "crm"
                        method: POST
                        route: "/teams"
                        body: "{ name: $args.name }"
                        selection: "{ id }"
                    )
            }

            type User {
                id: ID!
                name: String
                orders(userId: ID! @require(field: "id")): [Order]
                    @http(
                        source: "crm"
                        route: "/users/{$args.userId}/orders"
                        selection: "items[{ id total }]"
                    )
            }

            type Team {
                id: ID!
                members(teamId: ID! @require(field: "id")): [User]
                    @http(
                        source: "crm"
                        route: "/teams/{$args.teamId}/members"
                        selection: "items[{ id name }]"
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
            mutation {
              a: createUser(name: "a") {
                id
                orders {
                  id
                }
              }
              b: createTeam(name: "t") {
                id
                members {
                  id
                }
              }
            }
            """);

        // assert
        MatchSnapshot(plan);
    }

    [Fact]
    public void Plan_Should_PlanOneMutationStepPerRootField_When_RootFieldsReturnSameType()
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
                createUser(name: String!): User
                    @http(
                        source: "crm"
                        method: POST
                        route: "/users"
                        body: "{ name: $args.name }"
                        selection: "{ id name }"
                    )
                inviteUser(email: String!): User
                    @http(
                        source: "crm"
                        method: POST
                        route: "/invites"
                        body: "{ email: $args.email }"
                        selection: "{ id name }"
                    )
            }

            type User {
                id: ID!
                name: String
                orders(userId: ID! @require(field: "id")): [Order]
                    @http(
                        source: "crm"
                        route: "/users/{$args.userId}/orders"
                        selection: "items[{ id total }]"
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
            mutation {
              a: createUser(name: "a") {
                id
                orders {
                  id
                }
              }
              b: inviteUser(email: "e") {
                id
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
    public void Plan_Should_QueryChildConnector_When_QueryFieldReturnsMutationRoot()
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
                last: Mutation @map(selection: "{}")
            }

            type Mutation {
                ping: Int
                    @http(source: "crm", method: POST, route: "/ping", selection: "value")
            }
            """);

        // act
        var plan = PlanOperation(
            schema,
            """
            {
              last {
                ping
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
