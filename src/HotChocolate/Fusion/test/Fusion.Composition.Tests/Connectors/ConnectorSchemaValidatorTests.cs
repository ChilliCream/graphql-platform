using System.Collections.Immutable;
using HotChocolate.Fusion.Comparers;
using HotChocolate.Fusion.Logging;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Connectors;

public sealed class ConnectorSchemaValidatorTests
{
    [Fact]
    public void Validate_Should_Succeed_When_SchemaIsValid()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                schema
                    @httpSource(
                        name: "crm"
                        baseUrl: "https://crm.example.com"
                        headers: [{ name: "x-trace", from: "x-request-id" }, { name: "x-api", value: "1" }]
                    )
                    @httpSource(name: "billing", baseUrl: "https://billing.example.com") {
                    query: Query
                    mutation: Mutation
                }

                type Query {
                    userById(id: ID!): User
                        @lookup
                        @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name address: { city } }")
                    usersById(ids: [ID!]! @is(field: "id")): [User]
                        @lookup
                        @http(source: "crm", route: "/users?ids={$args.ids}", selection: "items[{ id name }]")
                    health: String @http(route: "https://status.example.com/health", selection: "status")
                    version: String @map(selection: "$('1')")
                    user: UserQueries @map(selection: "{}")
                }

                type Mutation {
                    rename(id: ID!, name: String!): User
                        @http(
                            source: "crm"
                            method: POST
                            route: "/users/{$args.id}"
                            headers: [{ name: "x-kind", value: "rename" }]
                            selection: "{ id name }"
                        )
                }

                type UserQueries {
                    byEmail(email: String!): User
                        @http(
                            source: "crm"
                            route: "/users?email={$args.email}"
                            headers: [{ name: "x-kind", value: "byEmail" }]
                            selection: "{ id name }"
                        )
                }

                type User {
                    id: ID!
                    name: String
                    address: Address
                    managerId: ID
                    manager(managerId: ID @require(field: "managerId")): User
                        @http(source: "crm", route: "/users/{$args.managerId}", selection: "{ id name }")
                    orders(userId: ID! @require(field: "id")): [Order]
                        @http(source: "billing", route: "/orders?user={$args.userId}", selection: "items[{ id total }]")
                }

                type Address {
                    city: String
                }

                type Order {
                    id: ID!
                    total: Float
                }
                """));
        var log = new CompositionLog();

        // act
        var isValid = ConnectorSchemaValidator.Validate(schemas.Single(), schemas, log);

        // assert
        Assert.True(isValid);
        Assert.True(log.IsEmpty);
    }

    [Theory]
    [InlineData("[{ id }]", 1)]
    [InlineData("id | [{ id }]", 6)]
    [InlineData("id ?? [{ id }]", 7)]
    public void Validate_Should_RejectRootList_When_UsedInRequire(string selection, int column)
    {
        // arrange
        var schema = new SourceSchemaText("crm", $$"""
            type Query {
                id: ID!
                user(ids: [ID!]! @require(field: "{{selection}}")): ID
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal("MAPPING_CONSTRUCT_NOT_ALLOWED", entry.Code);
        Assert.Equal(
            $"'root list' is not allowed in '@require' ('crm', 'Query.user(ids:)', 1:{column}): root lists are only allowed in connector request and response mappings.",
            entry.Message);
    }

    [Fact]
    public void Validate_Should_RejectRootList_When_UsedInIs()
    {
        // arrange
        var schema = new SourceSchemaText("crm", """
            type Query {
                user(id: ID! @is(field: "[{ id }]")): User @lookup
            }

            type User {
                id: ID!
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal("MAPPING_CONSTRUCT_NOT_ALLOWED", entry.Code);
        Assert.Equal(
            "'root list' is not allowed in '@is' ('crm', 'Query.user(id:)', 1:1): root lists are only allowed in connector request and response mappings.",
            entry.Message);
    }

    [Fact]
    public void Validate_Should_AcceptRootList_When_UsedInRequest()
    {
        // arrange
        var schema = new SourceSchemaText("crm", """
            type Query {
                user(id: ID!): ID
                    @http(method: POST, route: "https://crm.example.com/users", body: "[{ id: $args.id }]", selection: "id")
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsSuccess);
        Assert.Empty(log);
    }

    [Fact]
    public void Validate_Should_AcceptRootList_When_UsedInResponse()
    {
        // arrange
        var schema = new SourceSchemaText("crm", """
            type Query {
                users: [User!]! @http(route: "https://crm.example.com/users", selection: "[{ id name }]")
            }

            type User {
                id: ID!
                name: String
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsSuccess);
        Assert.Empty(log);
    }

    [Fact]
    public void Validate_Should_Fail_When_SourceIsDeclaredTwice()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                schema
                    @httpSource(name: "crm", baseUrl: "https://crm.example.com")
                    @httpSource(name: "crm", baseUrl: "https://crm2.example.com") {
                    query: Query
                }

                type Query {
                    version: String @http(source: "crm", route: "/version", selection: "version")
                }
                """));
        var log = new CompositionLog();

        // act
        var isValid = ConnectorSchemaValidator.Validate(schemas.Single(), schemas, log);

        // assert
        Assert.False(isValid);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorSourceDuplicated, entry.Code);
        Assert.Equal("The source 'crm' is declared more than once in schema 'crm'.", entry.Message);
    }

    [Fact]
    public void Validate_Should_Fail_When_SourceIsUnknown()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                    query: Query
                }

                type Query {
                    version: String @http(source: "billing", route: "/version", selection: "version")
                }
                """));
        var log = new CompositionLog();

        // act
        var isValid = ConnectorSchemaValidator.Validate(schemas.Single(), schemas, log);

        // assert
        Assert.False(isValid);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorSourceUnknown, entry.Code);
        Assert.Equal(
            "The connector on 'Query.version' in schema 'crm' references the unknown source 'billing'.",
            entry.Message);
    }

    [Fact]
    public void Validate_Should_Fail_When_RouteWithoutSourceIsNotAbsolute()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                type Query {
                    version: String @http(route: "/version", selection: "version")
                }
                """));
        var log = new CompositionLog();

        // act
        var isValid = ConnectorSchemaValidator.Validate(schemas.Single(), schemas, log);

        // assert
        Assert.False(isValid);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorRouteNotAbsolute, entry.Code);
        Assert.Equal(
            "The connector on 'Query.version' in schema 'crm' has no source, so its route must be "
            + "an absolute http or https URL.",
            entry.Message);
    }

    [Fact]
    public void Validate_Should_Fail_When_ConnectorHeaderSetsValueAndFrom()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                type Query {
                    version: String
                        @http(
                            route: "https://crm.example.com/version"
                            headers: [{ name: "x-trace", value: "1", from: "x-request-id" }]
                            selection: "version"
                        )
                }
                """));
        var log = new CompositionLog();

        // act
        var isValid = ConnectorSchemaValidator.Validate(schemas.Single(), schemas, log);

        // assert
        Assert.False(isValid);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorHeaderInvalid, entry.Code);
        Assert.Equal(
            "The header 'x-trace' on 'Query.version' in schema 'crm' must set exactly one of "
            + "'value' or 'from'.",
            entry.Message);
    }

    [Fact]
    public void Validate_Should_Fail_When_SourceHeaderSetsNeitherValueNorFrom()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                schema
                    @httpSource(
                        name: "crm"
                        baseUrl: "https://crm.example.com"
                        headers: [{ name: "x-trace" }]
                    ) {
                    query: Query
                }

                type Query {
                    version: String @http(source: "crm", route: "/version", selection: "version")
                }
                """));
        var log = new CompositionLog();

        // act
        var isValid = ConnectorSchemaValidator.Validate(schemas.Single(), schemas, log);

        // assert
        Assert.False(isValid);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorHeaderInvalid, entry.Code);
        Assert.Equal(
            "The header 'x-trace' on 'crm' in schema 'crm' must set exactly one of 'value' or 'from'.",
            entry.Message);
    }

    [Fact]
    public void Validate_Should_Fail_When_FieldIsNotProvidedByAnyConnector()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                    query: Query
                }

                type Query {
                    userById(id: ID!): User
                        @lookup
                        @http(source: "crm", route: "/users/{$args.id}", selection: "{ id }")
                }

                type User {
                    id: ID!
                    email: String
                }
                """));
        var log = new CompositionLog();

        // act
        var isValid = ConnectorSchemaValidator.Validate(schemas.Single(), schemas, log);

        // assert
        Assert.False(isValid);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorFieldNotProvided, entry.Code);
        Assert.Equal(
            "No connector provides the field 'User.email' in schema 'crm'. Add @http or @map to it, "
            + "or list it in the selection of a connector that returns 'User'.",
            entry.Message);
    }

    [Fact]
    public void Validate_Should_NotReportCoverage_When_SelectionCannotBeParsed()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                    query: Query
                }

                type Query {
                    userById(id: ID!): User
                        @lookup
                        @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name")
                }

                type User {
                    id: ID!
                    name: String
                }
                """));
        var log = new CompositionLog();

        // act
        ConnectorSchemaValidator.Validate(schemas.Single(), schemas, log);

        // assert
        Assert.True(log.IsEmpty);
    }

    [Fact]
    public void Validate_Should_NotReportCoverage_When_RequireMapCannotBeParsed()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                    query: Query
                }

                type Query {
                    userById(id: ID!): User
                        @lookup
                        @http(source: "crm", route: "/users/{$args.id}", selection: "{ id }")
                }

                type User {
                    id: ID!
                    managerId: ID
                    manager(managerId: ID @require(field: "managerId {")): User
                        @http(source: "crm", route: "/users/{$args.managerId}", selection: "{ id }")
                }
                """));
        var log = new CompositionLog();

        // act
        ConnectorSchemaValidator.Validate(schemas.Single(), schemas, log);

        // assert
        Assert.True(log.IsEmpty);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Validate_Should_CountExtendedRequirementReads_AsCoveredFields(bool includeUnprovided)
    {
        // arrange
        var unprovided = includeUnprovided ? "unprovided: Int" : "";
        var schemas = ParseAndPreprocess(new SourceSchemaText("crm", $$"""
            type Query {
                user: User @http(route: "https://crm.example.com/user", selection: "{ id }")
            }

            type User {
                id: ID!
                ids: [Int]
                fallback: Int
                value(id: Int @require(field: "ids->first() ?? fallback")): Int
                    @http(route: "https://crm.example.com/value/{$args.id}", selection: "value")
                {{unprovided}}
            }
            """));
        var log = new CompositionLog();

        // act
        var valid = ConnectorSchemaValidator.Validate(schemas.Single(), schemas, log);

        // assert
        Assert.Equal(!includeUnprovided, valid);
        Assert.Equal(includeUnprovided ? ["User.unprovided"] : [], log.Select(e => e.Coordinate.ToString()));
    }

    [Fact]
    public void Validate_Should_Fail_When_SchemaDefinesSubscriptionType()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                    query: Query
                    subscription: Subscription
                }

                type Query {
                    version: String @http(source: "crm", route: "/version", selection: "version")
                }

                type Subscription {
                    versionChanged: String
                }
                """));
        var log = new CompositionLog();

        // act
        var isValid = ConnectorSchemaValidator.Validate(schemas.Single(), schemas, log);

        // assert
        Assert.False(isValid);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorSubscriptionNotSupported, entry.Code);
        Assert.Equal("Schema 'crm' uses connectors and cannot define a Subscription type.", entry.Message);
    }

    [Fact]
    public void Validate_Should_Fail_When_SelectionProvidesFieldWithArguments()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                    query: Query
                }

                type Query {
                    userById(id: ID!): User
                        @lookup
                        @http(source: "crm", route: "/users/{$args.id}", selection: "{ id orders: { id } }")
                }

                type User {
                    id: ID!
                    orders(first: Int): [Order]
                }

                type Order {
                    id: ID!
                }
                """));
        var log = new CompositionLog();

        // act
        var isValid = ConnectorSchemaValidator.Validate(schemas.Single(), schemas, log);

        // assert
        Assert.False(isValid);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorSelectionProvidesFieldWithArguments, entry.Code);
        Assert.Equal(
            "The selection of the connector on 'Query.userById' in schema 'crm' provides "
            + "'User.orders', which declares arguments. A connector cannot provide a field with "
            + "arguments.",
            entry.Message);
    }

    [Fact]
    public void Validate_Should_Fail_When_ConnectorIsOnAnInterfaceField()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                    query: Query
                }

                type Query {
                    node: Node @http(source: "crm", route: "/node", selection: "{ id }")
                }

                interface Node {
                    id: ID! @map(selection: "id")
                }
                """));
        var log = new CompositionLog();

        // act
        var isValid = ConnectorSchemaValidator.Validate(schemas.Single(), schemas, log);

        // assert
        Assert.False(isValid);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorDirectiveMisplaced, entry.Code);
        Assert.Equal(
            "The '@map' directive on 'Node.id' in schema 'crm' is not on a field of an object type. "
            + "Connector directives can only be applied to fields of object types.",
            entry.Message);
    }

    [Fact]
    public void Validate_Should_Fail_When_OverrideNamesTheConnectorSchema()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                    query: Query
                }

                type Query {
                    version: String @http(source: "crm", route: "/version", selection: "version")
                }
                """),
            new SourceSchemaText(
                "billing",
                // lang=graphql
                """
                type Query {
                    version: String @override(from: "crm")
                }
                """));
        var log = new CompositionLog();

        // act
        var isValid = ConnectorSchemaValidator.Validate(schemas.Single(s => s.Name == "crm"), schemas, log);

        // assert
        Assert.False(isValid);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorOverrideFromConnectorSchema, entry.Code);
        Assert.Equal(
            "The @override on 'Query.version' in schema 'billing' names the connector schema 'crm'. "
            + "Overriding from a connector schema is not supported.",
            entry.Message);
    }

    [Fact]
    public void Validate_Should_Fail_When_SourceHasTheNameOfAnotherSourceSchema()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                schema @httpSource(name: "billing", baseUrl: "https://crm.example.com") {
                    query: Query
                }

                type Query {
                    version: String @http(source: "billing", route: "/version", selection: "version")
                }
                """),
            new SourceSchemaText(
                "billing",
                // lang=graphql
                """
                type Query {
                    invoiceCount: Int
                }
                """));
        var log = new CompositionLog();

        // act
        var isValid = ConnectorSchemaValidator.Validate(
            schemas.Single(s => s.Name == "crm"),
            schemas,
            log);

        // assert
        Assert.False(isValid);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorSourceNameConflict, entry.Code);
        Assert.Equal(
            "The source 'billing' in schema 'crm' has the name of the source schema 'billing'. "
            + "Source names and source schema names share one namespace in the source schema "
            + "settings, so they must be unique.",
            entry.Message);
    }

    [Fact]
    public void Validate_Should_ReportOnce_When_TwoConnectorSchemasDeclareTheSameSource()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                schema @httpSource(name: "api", baseUrl: "https://crm.example.com") {
                    query: Query
                }

                type Query {
                    version: String @http(source: "api", route: "/version", selection: "version")
                }
                """),
            new SourceSchemaText(
                "billing",
                // lang=graphql
                """
                schema @httpSource(name: "api", baseUrl: "https://billing.example.com") {
                    query: Query
                }

                type Query {
                    invoiceCount: Int @http(source: "api", route: "/count", selection: "count")
                }
                """));
        var log = new CompositionLog();

        // act
        var results = schemas
            .Select(s => ConnectorSchemaValidator.Validate(s, schemas, log))
            .ToArray();

        // assert
        Assert.Equal([true, false], results);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorSourceNameConflict, entry.Code);
        Assert.Equal(
            "The source 'api' in schema 'crm' is also declared in schema 'billing'. "
            + "Source names share one namespace in the source schema settings, "
            + "so they must be unique.",
            entry.Message);
    }

    [Fact]
    public void Validate_Should_Succeed_When_SourceHasTheNameOfItsOwnSchema()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                    query: Query
                }

                type Query {
                    version: String @http(source: "crm", route: "/version", selection: "version")
                }
                """),
            new SourceSchemaText(
                "billing",
                // lang=graphql
                """
                schema @httpSource(name: "payments", baseUrl: "https://billing.example.com") {
                    query: Query
                }

                type Query {
                    invoiceCount: Int @http(source: "payments", route: "/count", selection: "count")
                }
                """),
            new SourceSchemaText(
                "shipping",
                // lang=graphql
                """
                type Query {
                    parcelCount: Int
                }
                """));
        var log = new CompositionLog();

        // act
        var results = schemas
            .Where(ConnectorSchemaDetector.IsConnectorSchema)
            .Select(s => ConnectorSchemaValidator.Validate(s, schemas, log))
            .ToArray();

        // assert
        Assert.Equal([true, true], results);
        Assert.True(log.IsEmpty);
    }

    [Fact]
    public void Compose_Should_Fail_When_SourceHasTheNameOfAnotherSourceSchema()
    {
        // arrange
        SourceSchemaText[] schemas =
        [
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                schema @httpSource(name: "billing", baseUrl: "https://crm.example.com") {
                    query: Query
                }

                type Query {
                    version: String @http(source: "billing", route: "/version", selection: "version")
                }
                """),
            new SourceSchemaText(
                "billing",
                // lang=graphql
                """
                type Query {
                    invoiceCount: Int
                }
                """)
        ];

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas(schemas);

        // assert
        Assert.True(result.IsFailure);
        Assert.Contains(log, e => e.Code == LogEntryCodes.ConnectorSourceNameConflict);
    }

    [Fact]
    public void Compose_Should_StopBeforeTheSplit_When_ConnectorSchemaIsInvalid()
    {
        // arrange
        SourceSchemaText[] schemas =
        [
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                type Query {
                    version: String @http(route: "/version", selection: "version")
                }
                """)
        ];

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas(schemas);

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorRouteNotAbsolute, entry.Code);
    }

    [Fact]
    public void Validate_Should_Fail_When_MapOnMutationRootReturnsObject()
    {
        // arrange
        const string types =
            """
            type Mutation {
                user: UserMutations @map(selection: "{}")
            }

            type UserMutations {
                rename(id: ID!, name: String!): User
                    @http(source: "crm", method: PATCH, route: "/users/{$args.id}", selection: "{ id }")
            }
            """;

        // act
        var (isValid, log) = ValidateCrm(types);

        // assert
        Assert.False(isValid);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorMapOnMutationRoot, entry.Code);
        Assert.Equal("Mutation.user", entry.Coordinate?.ToString());
        Assert.Equal(
            "The field 'Mutation.user' in schema 'crm' uses '@map', but a root mutation field must be "
            + "resolved by a call. Declare its fields directly on 'Mutation'.",
            entry.Message);
    }

    [Fact]
    public void Validate_Should_Fail_When_MapOnMutationRootReturnsScalar()
    {
        // arrange
        const string types =
            """
            type Mutation {
                ping: Int @map(selection: "$(1)")
            }
            """;

        // act
        var (isValid, log) = ValidateCrm(types);

        // assert
        Assert.False(isValid);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorMapOnMutationRoot, entry.Code);
        Assert.Equal("Mutation.ping", entry.Coordinate?.ToString());
        Assert.Equal(
            "The field 'Mutation.ping' in schema 'crm' uses '@map', but a root mutation field must be "
            + "resolved by a call. Resolve it with a connector call or a source schema.",
            entry.Message);
    }

    [Fact]
    public void Validate_Should_Fail_When_MapOnMutationRootReturnsList()
    {
        // arrange
        const string types =
            """
            type Mutation {
                tags: [String] @map(selection: "$([])")
            }
            """;

        // act
        var (isValid, log) = ValidateCrm(types);

        // assert
        Assert.False(isValid);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorMapOnMutationRoot, entry.Code);
        Assert.Equal("Mutation.tags", entry.Coordinate?.ToString());
        Assert.Equal(
            "The field 'Mutation.tags' in schema 'crm' uses '@map', but a root mutation field must be "
            + "resolved by a call. Resolve it with a connector call or a source schema.",
            entry.Message);
    }

    [Fact]
    public void Validate_Should_Fail_When_MapOnMutationRootHasArguments()
    {
        // arrange
        const string types =
            """
            type Mutation {
                user(id: ID!): UserMutations @map(selection: "{}")
            }

            type UserMutations {
                rename(name: String!): User
                    @http(source: "crm", method: PATCH, route: "/users", selection: "{ id }")
            }
            """;

        // act
        var (isValid, log) = ValidateCrm(types);

        // assert
        Assert.False(isValid);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorMapOnMutationRoot, entry.Code);
        Assert.Equal("Mutation.user", entry.Coordinate?.ToString());
        Assert.Equal(
            "The field 'Mutation.user' in schema 'crm' uses '@map', but a root mutation field must be "
            + "resolved by a call. Declare its fields directly on 'Mutation'.",
            entry.Message);
    }

    [Fact]
    public void Validate_Should_AdviseDeclaringFields_When_MapOnMutationRootReturnsList()
    {
        // arrange
        const string types =
            """
            type Mutation {
                users: [UserMutations!]! @map(selection: "[]")
            }

            type UserMutations {
                touch: Int @http(source: "crm", method: POST, route: "/touch", selection: "value")
            }
            """;

        // act
        var (isValid, log) = ValidateCrm(types);

        // assert
        Assert.False(isValid);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorMapOnMutationRoot, entry.Code);
        Assert.Equal(
            "The field 'Mutation.users' in schema 'crm' uses '@map', but a root mutation field must be "
            + "resolved by a call. Declare its fields directly on 'Mutation'.",
            entry.Message);
    }

    [Fact]
    public void Validate_Should_AdviseDeclaringFields_When_ResultHasOnlyMapFields()
    {
        // arrange
        const string types =
            """
            type Mutation {
                user: UserMutations @map(selection: "{}")
            }

            type UserMutations {
                count: Int @map(selection: "$(1)")
            }
            """;

        // act
        var (isValid, log) = ValidateCrm(types);

        // assert
        Assert.False(isValid);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorMapOnMutationRoot, entry.Code);
        Assert.Equal(
            "The field 'Mutation.user' in schema 'crm' uses '@map', but a root mutation field must be "
            + "resolved by a call. Declare its fields directly on 'Mutation'.",
            entry.Message);
    }

    [Fact]
    public void Validate_Should_ReportOneError_When_MapOnMutationRootProvidesFieldsOfResult()
    {
        // arrange
        const string types =
            """
            type Mutation {
                me: Profile @map(selection: "{ bio: $('x') }")
            }

            type Profile {
                bio: String
            }
            """;

        // act
        var (isValid, log) = ValidateCrm(types);

        // assert
        Assert.False(isValid);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorMapOnMutationRoot, entry.Code);
        Assert.Equal("Mutation.me", entry.Coordinate?.ToString());
        Assert.Equal(
            "The field 'Mutation.me' in schema 'crm' uses '@map', but a root mutation field must be "
            + "resolved by a call. Resolve it with a connector call or a source schema.",
            entry.Message);
    }

    [Fact]
    public void Validate_Should_NotAdviseDeclaringFields_When_MapOnMutationRootReturnsEntity()
    {
        // arrange
        const string types =
            """
            type Mutation {
                me: User @map(selection: "{ id name }")
            }
            """;

        // act
        var (isValid, log) = ValidateCrm(types);

        // assert
        Assert.False(isValid);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorMapOnMutationRoot, entry.Code);
        Assert.Equal("Mutation.me", entry.Coordinate?.ToString());
        Assert.Equal(
            "The field 'Mutation.me' in schema 'crm' uses '@map', but a root mutation field must be "
            + "resolved by a call. Resolve it with a connector call or a source schema.",
            entry.Message);
    }

    [Fact]
    public void Validate_Should_Fail_When_MapIsOnExtensionOfMutationRoot()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                    query: Query
                    mutation: Mutation
                }

                type Query {
                    ping: Int @http(source: "crm", route: "/ping", selection: "value")
                }

                type Mutation {
                    pong: Int @http(source: "crm", method: POST, route: "/pong", selection: "value")
                }

                extend type Mutation {
                    tick: Int @map(selection: "$(1)")
                }
                """));
        var log = new CompositionLog();

        // act
        var isValid = ConnectorSchemaValidator.Validate(schemas.Single(), schemas, log);

        // assert
        Assert.False(isValid);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorMapOnMutationRoot, entry.Code);
        Assert.Equal("Mutation.tick", entry.Coordinate?.ToString());
        Assert.Equal(
            "The field 'Mutation.tick' in schema 'crm' uses '@map', but a root mutation field must be "
            + "resolved by a call. Resolve it with a connector call or a source schema.",
            entry.Message);
    }

    [Fact]
    public void Validate_Should_Fail_When_MutationRootHasAnotherName()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                    query: Query
                    mutation: Changes
                }

                type Query {
                    ping: Int @http(source: "crm", route: "/ping", selection: "value")
                }

                type Changes {
                    user: UserChanges @map(selection: "{}")
                }

                type UserChanges {
                    touch: Int @http(source: "crm", method: POST, route: "/touch", selection: "value")
                }
                """));
        var log = new CompositionLog();

        // act
        var isValid = ConnectorSchemaValidator.Validate(schemas.Single(), schemas, log);

        // assert
        Assert.False(isValid);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorMapOnMutationRoot, entry.Code);
        Assert.Equal("Changes.user", entry.Coordinate?.ToString());
        Assert.Equal(
            "The field 'Changes.user' in schema 'crm' uses '@map', but a root mutation field must be "
            + "resolved by a call. Declare its fields directly on 'Changes'.",
            entry.Message);
    }

    [Fact]
    public void Validate_Should_Succeed_When_TypeIsNamedMutationButIsNotTheMutationRoot()
    {
        // arrange
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                // lang=graphql
                """
                schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                    query: Query
                    mutation: Changes
                }

                type Query {
                    ping: Int @http(source: "crm", route: "/ping", selection: "value")
                    last: Mutation @map(selection: "{}")
                }

                type Changes {
                    touch: Int @http(source: "crm", method: POST, route: "/touch", selection: "value")
                }

                type Mutation {
                    version: Int @map(selection: "$(1)")
                }
                """));
        var log = new CompositionLog();

        // act
        var isValid = ConnectorSchemaValidator.Validate(schemas.Single(), schemas, log);

        // assert
        Assert.True(isValid);
        Assert.True(log.IsEmpty);
    }

    [Fact]
    public void Validate_Should_Succeed_When_MapIsBelowRootMutationField()
    {
        // arrange
        const string types =
            """
            type Mutation {
                createUser(name: String!): User
                    @http(source: "crm", method: POST, route: "/users", selection: "{ id }")
            }

            type Stats {
                count: Int
            }

            extend type User {
                stats: Stats @map(selection: "{ count: $(1) }")
            }
            """;

        // act
        var (isValid, log) = ValidateCrm(types);

        // assert
        Assert.True(isValid);
        Assert.True(log.IsEmpty);
    }

    [Fact]
    public void Validate_Should_Succeed_When_MapOnQueryRootGroupsConnectors()
    {
        // arrange
        const string types =
            """
            extend type Query {
                users: UserQueries @map(selection: "{}")
            }

            type Mutation {
                touch: Int @http(source: "crm", method: POST, route: "/touch", selection: "value")
            }

            type UserQueries {
                count: Int @http(source: "crm", route: "/users/count", selection: "total")
            }
            """;

        // act
        var (isValid, log) = ValidateCrm(types);

        // assert
        Assert.True(isValid);
        Assert.True(log.IsEmpty);
    }

    [Fact]
    public void Validate_Should_Fail_When_MutationRootFieldHasNoConnector()
    {
        // arrange
        const string types =
            """
            type Mutation {
                ping: Int
            }
            """;

        // act
        var (isValid, log) = ValidateCrm(types);

        // assert
        Assert.False(isValid);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorFieldNotProvided, entry.Code);
        Assert.Equal("Mutation.ping", entry.Coordinate?.ToString());
        Assert.Equal(
            "No connector provides the field 'Mutation.ping' in schema 'crm'. A root mutation field "
            + "must be resolved by a call. Add '@http' to it, or remove it here and resolve it in a "
            + "source schema.",
            entry.Message);
    }

    [Fact]
    public void Validate_Should_Fail_When_MapOnMutationRootReturnsNonNullObject()
    {
        // arrange
        const string types =
            """
            type Mutation {
                user: UserMutations! @map(selection: "{}")
            }

            type UserMutations {
                rename(id: ID!, name: String!): User
                    @http(source: "crm", method: PATCH, route: "/users/{$args.id}", selection: "{ id }")
            }
            """;

        // act
        var (isValid, log) = ValidateCrm(types);

        // assert
        Assert.False(isValid);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorMapOnMutationRoot, entry.Code);
        Assert.Equal(
            "The field 'Mutation.user' in schema 'crm' uses '@map', but a root mutation field must be "
            + "resolved by a call. Declare its fields directly on 'Mutation'.",
            entry.Message);
    }

    [Fact]
    public void Validate_Should_NotAdviseDeclaringFields_When_OnlySomeFieldsOfResultHaveHttp()
    {
        // arrange
        const string types =
            """
            type Mutation {
                user: UserMutations @map(selection: "{ id: $(1) }")
            }

            type UserMutations {
                id: ID!
                touch(id: ID! @require(field: "id")): Int
                    @http(source: "crm", method: POST, route: "/users/{$args.id}/touch", selection: "value")
            }
            """;

        // act
        var (isValid, log) = ValidateCrm(types);

        // assert
        Assert.False(isValid);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorMapOnMutationRoot, entry.Code);
        Assert.Equal(
            "The field 'Mutation.user' in schema 'crm' uses '@map', but a root mutation field must be "
            + "resolved by a call. Resolve it with a connector call or a source schema.",
            entry.Message);
    }

    [Fact]
    public void Validate_Should_AdviseDeclaringFields_When_ResultGroupsAnotherGroupingField()
    {
        // arrange
        const string types =
            """
            type Mutation {
                user: UserMutations @map(selection: "{}")
            }

            type UserMutations {
                orders: OrderMutations @map(selection: "{}")
            }

            type OrderMutations {
                touch: Int @http(source: "crm", method: POST, route: "/orders/touch", selection: "value")
            }
            """;

        // act
        var (isValid, log) = ValidateCrm(types);

        // assert
        Assert.False(isValid);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorMapOnMutationRoot, entry.Code);
        Assert.Equal(
            "The field 'Mutation.user' in schema 'crm' uses '@map', but a root mutation field must be "
            + "resolved by a call. Declare its fields directly on 'Mutation'.",
            entry.Message);
    }

    [Theory]
    [InlineData(
        """
        extend type Query {
            last: Mutation @http(source: "crm", route: "/last", selection: "{ ping }")
        }

        type Mutation {
            ping: Int
        }
        """,
        "Query.last",
        "Mutation.ping")]
    [InlineData(
        """
        extend type Query {
            last: Mutation @map(selection: "{ ping: $(1) }")
        }

        type Mutation {
            ping: Int
        }
        """,
        "Query.last",
        "Mutation.ping")]
    [InlineData(
        """
        extend type Query {
            last: Mutation @http(source: "crm", route: "/last", selection: "{ ping }")
        }

        type Mutation {
            ping: Int @http(source: "crm", method: POST, route: "/ping", selection: "value")
        }
        """,
        "Query.last",
        "Mutation.ping")]
    [InlineData(
        """
        extend type Query {
            last: Mutation @http(source: "crm", route: "/last", selection: "{ rename }")
        }

        type Mutation {
            rename(name: String!): String
        }
        """,
        "Query.last",
        "Mutation.rename")]
    [InlineData(
        """
        extend type Query {
            run: Payload @http(source: "crm", route: "/run", selection: "{ mutation: { ping } }")
        }

        type Payload {
            mutation: Mutation
        }

        type Mutation {
            ping: Int
        }
        """,
        "Query.run",
        "Mutation.ping")]
    [InlineData(
        """
        extend type Query {
            lasts: [Mutation] @http(source: "crm", route: "/lasts", selection: "[{ ping }]")
        }

        type Mutation {
            ping: Int
        }
        """,
        "Query.lasts",
        "Mutation.ping")]
    [InlineData(
        """
        extend type Query {
            pinger: Pingable @http(source: "crm", route: "/pinger", selection: "{ ping }")
        }

        interface Pingable {
            ping: Int
        }

        type Mutation implements Pingable {
            ping: Int
        }
        """,
        "Query.pinger",
        "Mutation.ping")]
    [InlineData(
        """
        extend type Query {
            outcome: Outcome @http(source: "crm", route: "/outcome", selection: "{ ping }")
        }

        union Outcome = Mutation | Other

        type Other {
            ping: Int
        }

        type Mutation {
            ping: Int
        }
        """,
        "Query.outcome",
        "Mutation.ping")]
    [InlineData(
        """
        extend type Query {
            run: Payload @http(
                source: "crm",
                route: "/run",
                selection: "{ next: { mutation: { ping } } }")
        }

        type Payload {
            next: Next
        }

        type Next {
            mutation: Mutation
        }

        type Mutation {
            ping: Int
        }
        """,
        "Query.run",
        "Mutation.ping")]
    public void Validate_Should_Fail_When_SelectionProvidesRootMutationField(
        string types,
        string connector,
        string providedField)
    {
        // arrange

        // act
        var (isValid, log) = ValidateCrm(types);

        // assert
        Assert.False(isValid);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorSelectionProvidesMutationField, entry.Code);
        Assert.Equal(connector, entry.Coordinate?.ToString());
        Assert.Equal(
            $"The selection of the connector on '{connector}' in schema 'crm' provides the root "
            + $"mutation field '{providedField}'. Remove it from the selection; a root mutation "
            + "field must be resolved by its own connector call or by a source schema.",
            entry.Message);
    }

    [Fact]
    public void Validate_Should_Succeed_When_SelectionProvidesFieldOfQueryRoot()
    {
        // arrange
        const string types =
            """
            extend type Query {
                current: Query @http(source: "crm", route: "/current", selection: "{ ping }")
                ping: Int
            }

            type Mutation {
                touch: Int @http(source: "crm", method: POST, route: "/touch", selection: "value")
            }
            """;

        // act
        var (isValid, log) = ValidateCrm(types);

        // assert
        Assert.True(isValid);
        Assert.True(log.IsEmpty);
    }

    [Fact]
    public void Validate_Should_Fail_When_LookupKeyNamesRootMutationField()
    {
        // arrange
        const string types =
            """
            extend type Query {
                mutationById(ping: Int! @is(field: "ping")): Mutation
                    @lookup
                    @http(source: "crm", route: "/m/{$args.ping}", selection: "{}")
            }

            type Mutation {
                ping: Int
            }
            """;

        // act
        var (isValid, log) = ValidateCrm(types);

        // assert
        Assert.False(isValid);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorFieldNotProvided, entry.Code);
        Assert.Equal("Mutation.ping", entry.Coordinate?.ToString());
        Assert.Equal(
            "No connector provides the field 'Mutation.ping' in schema 'crm'. A root mutation field "
            + "must be resolved by a call. Add '@http' to it, or remove it here and resolve it in a "
            + "source schema.",
            entry.Message);
    }

    private static (bool IsValid, CompositionLog Log) ValidateCrm(string types)
    {
        var schemas = ParseAndPreprocess(
            new SourceSchemaText(
                "crm",
                $$"""
                schema @httpSource(name: "crm", baseUrl: "https://crm.example.com") {
                    query: Query
                    mutation: Mutation
                }

                type Query {
                    userById(id: ID!): User
                        @lookup
                        @http(source: "crm", route: "/users/{$args.id}", selection: "{ id name }")
                }

                type User {
                    id: ID!
                    name: String
                }

                {{types}}
                """));
        var log = new CompositionLog();
        var isValid = ConnectorSchemaValidator.Validate(schemas.Single(), schemas, log);

        return (isValid, log);
    }

    private static ImmutableSortedSet<MutableSchemaDefinition> ParseAndPreprocess(
        params SourceSchemaText[] sourceSchemaTexts)
    {
        var log = new CompositionLog();
        var schemas = ImmutableSortedSet.CreateRange(
            new SchemaByNameComparer<MutableSchemaDefinition>(),
            sourceSchemaTexts.Select(t => new SourceSchemaParser(t, log).Parse().Value));

        foreach (var schema in schemas)
        {
            new SourceSchemaPreprocessor(schema, schemas, log).Preprocess();
        }

        Assert.True(log.IsEmpty);

        return schemas;
    }
}
