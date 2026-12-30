using HotChocolate.Fusion.Logging;

namespace HotChocolate.Fusion.Connectors;

public sealed class ConnectorSelectionCompositionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Compose_Should_FailWithSyntaxError_When_ConnectorSelectionIsMalformed(bool withSibling)
    {
        // arrange
        const string selection = "{ id name";
        var sibling = withSibling ? "health: String @map(selection: \"status\")" : "";
        var schema = CreateSchema(selection, sibling);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.MappingInvalidSyntax, entry.Code);
        Assert.Equal("Query.userById", entry.Coordinate?.ToString());
        Assert.Equal(
            "'mapping text' is not allowed in 'selection' ('crm', 'Query.userById', 1:10): "
            + "Expected a 'Name'-token, but found a 'EndOfFile'-token.",
            entry.Message);
    }

    [Fact]
    public void Compose_Should_KeepConnectorField_When_SelectionIsComplete()
    {
        // arrange
        var schema = CreateSchema("{ id name }", "health: String @map(selection: \"status\")");

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsSuccess);
        Assert.True(log.IsEmpty);
        Assert.Equal(
            ["health", "userById"],
            result.Value.QueryType!.Fields.AsEnumerable().Select(f => f.Name).Order());
    }

    [Fact]
    public void Compose_Should_ReportMissingFields_When_MatchArmHasThreeItems()
    {
        // arrange
        var schema = CreateSchema("$args.id->match(['a', { id: 1, name: 'a' }, 'b'])", "");

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsFailure);
        Assert.All(log, entry => Assert.Equal(LogEntryCodes.ConnectorFieldNotProvided, entry.Code));
        Assert.Equal(
            ["User.id", "User.name"],
            log.Select(entry => entry.Coordinate?.ToString()).Order());
    }

    [Fact]
    public void Compose_Should_ReportMissingField_When_SelectionIsIncomplete()
    {
        // arrange
        var schema = CreateSchema("{ id }", "health: String @map(selection: \"status\")");

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorFieldNotProvided, entry.Code);
        Assert.Equal("User.name", entry.Coordinate?.ToString());
    }

    [Fact]
    public void Compose_Should_SkipConnector_When_ValidSelectionProvidesNoFields()
    {
        // arrange
        var schema = CreateSchema(
            "{}",
            "users: [User] @http(route: \"https://crm.example.com/users\", "
            + "selection: \"items[{ id name }]\")");

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsSuccess);
        Assert.True(log.IsEmpty);
        Assert.Equal("users", Assert.Single(result.Value.QueryType!.Fields.AsEnumerable()).Name);
    }

    [Fact]
    public void Compose_Should_KeepConnectorField_When_SelectionIsObjectLiteral()
    {
        // arrange
        var schema = CreateSchema(
            "$({ id: 1, name: 'a' })",
            "health: String @map(selection: \"status\")");

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsSuccess);
        Assert.True(log.IsEmpty);
        Assert.Equal(
            ["health", "userById"],
            result.Value.QueryType!.Fields.AsEnumerable().Select(f => f.Name).Order());
    }

    [Theory]
    [InlineData("{ id nope }")]
    [InlineData("$({ id: 1, nope: 2 })")]
    public void Compose_Should_ReportMissingField_When_SelectionNamesUnknownField(string selection)
    {
        // arrange
        var schema = CreateSchema(selection, "health: String @map(selection: \"status\")");

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorFieldNotProvided, entry.Code);
        Assert.Equal("User.name", entry.Coordinate?.ToString());
    }

    [Fact]
    public void Compose_Should_Fail_When_ObjectLiteralProvidesFieldWithArguments()
    {
        // arrange
        var schema = new SourceSchemaText(
            "crm",
            """
            type Query {
                userById(id: ID!): User
                    @http(
                        route: "https://crm.example.com/users/{$args.id}"
                        selection: "$({ name: 'a' })")
            }

            type User {
                name(format: String): String
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorSelectionProvidesFieldWithArguments, entry.Code);
        Assert.Equal("Query.userById", entry.Coordinate?.ToString());
    }

    [Fact]
    public void Compose_Should_KeepMapField_When_BracedSelectionProvidesData()
    {
        // arrange
        var schema = CreateMapSchema(
            "stats: Stats @map(selection: \"{ count: $(1) }\")",
            "type Stats { count: Int }");

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsSuccess);
        Assert.True(log.IsEmpty);
        result.Value.ToString().MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query @fusion__type(schema: CRM_QUERY_STATS_0) {
              stats: Stats
                @fusion__field(schema: CRM_QUERY_STATS_0)
                @fusion__map(schema: CRM_QUERY_STATS_0, selection: "{ count: $(1) }")
            }

            type Stats @fusion__type(schema: CRM_QUERY_STATS_0) {
              count: Int @fusion__field(schema: CRM_QUERY_STATS_0)
            }
            """);
    }

    [Fact]
    public void Compose_Should_KeepMapField_When_ObjectLiteralProvidesData()
    {
        // arrange
        var schema = CreateMapSchema(
            "stats: Stats @map(selection: \"$({ count: 1 })\")",
            "type Stats { count: Int }");

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsSuccess);
        Assert.True(log.IsEmpty);
        result.Value.ToString().MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query @fusion__type(schema: CRM_QUERY_STATS_0) {
              stats: Stats
                @fusion__field(schema: CRM_QUERY_STATS_0)
                @fusion__map(schema: CRM_QUERY_STATS_0, selection: "$({ count: 1 })")
            }

            type Stats @fusion__type(schema: CRM_QUERY_STATS_0) {
              count: Int @fusion__field(schema: CRM_QUERY_STATS_0)
            }
            """);
    }

    [Theory]
    [InlineData("{ total: $(1) }")]
    [InlineData("$({ total: 1 })")]
    public void Compose_Should_ReportMissingKey_When_MapFieldWithDataHasConnectorsBelow(string selection)
    {
        // arrange
        var schema = CreateMapSchema(
            $"user: UserQueries @map(selection: \"{selection}\")",
            """
            type UserQueries {
                total: Int
                byId(id: ID!): User
                    @http(route: "https://crm.example.com/users/{$args.id}", selection: "{ id }")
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
        Assert.Equal(LogEntryCodes.ConnectorParentKeyMissing, entry.Code);
        Assert.Equal("UserQueries.byId", entry.Coordinate?.ToString());
        Assert.Equal(
            "The connector on 'UserQueries.byId' in schema 'crm' needs a key for 'UserQueries': "
            + "require a field of 'UserQueries' or declare a @lookup for it.",
            entry.Message);
    }

    [Fact]
    public void Compose_Should_KeepMapField_When_DataProvidesKeyForConnectorsBelow()
    {
        // arrange
        var schema = CreateMapSchema(
            """
            user: UserQueries @map(selection: "{ id: $(1) }")
                userQueriesById(id: ID!): UserQueries
                    @lookup
                    @http(route: "https://crm.example.com/user-queries/{$args.id}", selection: "{ id }")
            """,
            """
            type UserQueries {
                id: ID!
                byId(id: ID!): User
                    @http(route: "https://crm.example.com/users/{$args.id}", selection: "{ id }")
            }

            type User {
                id: ID!
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsSuccess);
        Assert.True(log.IsEmpty);
        Assert.Equal(
            ["user", "userQueriesById"],
            result.Value.QueryType!.Fields.AsEnumerable().Select(f => f.Name).Order());
    }

    [Fact]
    public void Compose_Should_ReportMissingKey_When_HttpFieldWithoutDataHasConnectorsBelow()
    {
        // arrange
        var schema = CreateMapSchema(
            "user: UserQueries @http(route: \"https://crm.example.com/me\", selection: \"{}\")",
            """
            type UserQueries {
                byId(id: ID!): User
                    @http(route: "https://crm.example.com/users/{$args.id}", selection: "{ id }")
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
        Assert.Equal(LogEntryCodes.ConnectorParentKeyMissing, entry.Code);
        Assert.Equal("UserQueries.byId", entry.Coordinate?.ToString());
    }

    [Fact]
    public void Compose_Should_ReportUnsatisfiableQueryPath_When_MapFieldsProvidePartsOfTypeWithoutKey()
    {
        // arrange
        var schema = new SourceSchemaText(
            "crm",
            """
            type Query {
                a: Stats @map(selection: "{ count: $(1) }")
                b: Stats @map(selection: "{ label: $('x') }")
            }

            type Stats {
                count: Int
                label: String
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsFailure);
        log.Select(entry => $"{entry.Code}: {entry.Message}").MatchInlineSnapshots(
        [
            """
            UNSATISFIABLE_QUERY_PATH: Unable to access the field 'Stats.label' on path 'CRM_QUERY_A_0:Query.a<Stats>'.
              Unable to transition between schemas 'CRM_QUERY_A_0' and 'CRM_QUERY_B_0' for access to field 'CRM_QUERY_B_0:Stats.label<String>'.
                No lookups found for type 'Stats' in schema 'CRM_QUERY_B_0'.
            """,
            """
            UNSATISFIABLE_QUERY_PATH: Unable to access the field 'Stats.count' on path 'CRM_QUERY_B_0:Query.b<Stats>'.
              Unable to transition between schemas 'CRM_QUERY_B_0' and 'CRM_QUERY_A_0' for access to field 'CRM_QUERY_A_0:Stats.count<Int>'.
                No lookups found for type 'Stats' in schema 'CRM_QUERY_A_0'.
            """
        ]);
    }

    [Fact]
    public void Compose_Should_ReportUnsatisfiableQueryPath_When_MapFieldDoesNotProvideKeyOfLookup()
    {
        // arrange
        var schema = new SourceSchemaText(
            "crm",
            """
            type Query {
                viewer: User @map(selection: "{ name: $('a') }")
                userById(id: ID!): User
                    @lookup
                    @http(route: "https://crm.example.com/users/{$args.id}", selection: "{ id name }")
            }

            type User {
                id: ID!
                name: String
            }
            """);

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas([schema]);

        // assert
        Assert.True(result.IsFailure);
        log.Select(entry => $"{entry.Code}: {entry.Message}").MatchInlineSnapshots(
        [
            """
            UNSATISFIABLE_QUERY_PATH: Unable to access the field 'User.id' on path 'CRM_QUERY_VIEWER_0:Query.viewer<User>'.
              Unable to transition between schemas 'CRM_QUERY_VIEWER_0' and 'CRM_QUERY_USER_BY_ID_0' for access to field 'CRM_QUERY_USER_BY_ID_0:User.id<ID>'.
                Unable to satisfy the requirement '{ id }' for lookup 'userById' in schema 'CRM_QUERY_USER_BY_ID_0'.
                  Unable to satisfy the requirement 'id'.
                    Unable to access the required field 'User.id' on path 'CRM_QUERY_VIEWER_0:Query.viewer<User>'.
                      No other schemas contain the field 'User.id'.
            """
        ]);
    }

    [Fact]
    public void Compose_Should_ReportInvalidFieldSharing_When_MapFieldAndOtherSchemaProvideSameField()
    {
        // arrange
        var schemas = CreateSharedFieldSchemas("");

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas(schemas);

        // assert
        Assert.True(result.IsFailure);
        log.Select(entry => $"{entry.Code}: {entry.Message}").MatchInlineSnapshots(
        [
            "INVALID_FIELD_SHARING: The field 'Stats.count' in schema 'crm_Query_stats_0' must be shareable.",
            "INVALID_FIELD_SHARING: The field 'Stats.count' in schema 'other_Query_otherStats_0' must be shareable."
        ]);
    }

    [Fact]
    public void Compose_Should_KeepBothFields_When_MapFieldAndOtherSchemaShareTheField()
    {
        // arrange
        var schemas = CreateSharedFieldSchemas(" @shareable");

        // act
        var (result, log) = CompositionTestHelper.ComposeSourceSchemas(schemas);

        // assert
        Assert.True(result.IsSuccess);
        Assert.True(log.IsEmpty);
        Assert.Equal(
            ["otherStats", "stats"],
            result.Value.QueryType!.Fields.AsEnumerable().Select(f => f.Name).Order());
    }

    private static SourceSchemaText[] CreateSharedFieldSchemas(string shareable)
        =>
        [
            new(
                "crm",
                $$"""
                type Query {
                    stats: Stats @map(selection: "{ count: $(1) }")
                }

                type Stats {
                    count: Int{{shareable}}
                }
                """),
            new(
                "other",
                $$"""
                type Query {
                    otherStats: Stats
                        @http(route: "https://other.example.com/stats", selection: "{ count }")
                }

                type Stats {
                    count: Int{{shareable}}
                }
                """)
        ];

    private static SourceSchemaText CreateMapSchema(string queryFields, string types)
        => new(
            "crm",
            $$"""
            type Query {
                {{queryFields}}
            }

            {{types}}
            """);

    private static SourceSchemaText CreateSchema(string selection, string sibling)
        => new(
            "crm",
            $$"""
            type Query {
                userById(id: ID!): User
                    @http(route: "https://crm.example.com/users/{$args.id}", selection: "{{selection}}")
                {{sibling}}
            }

            type User {
                id: ID!
                name: String
            }
            """);
}
