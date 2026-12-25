using HotChocolate.Fusion.Types;
using HotChocolate.Fusion.Types.Metadata;
using HotChocolate.Language;

namespace HotChocolate.Fusion;

public sealed class ConnectorAttachmentTests
{
    private const string CreateSource = "crm_UserMutation_create_0";
    private const string LabelSource = "CRM_USER_MUTATION_LABEL_0";

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Compile_Should_DistinguishRootAndChildAttachments_When_LabelsAreIdentical(
        bool moveHttp,
        bool moveMap)
    {
        // arrange
        var children = CompileMutationGroup(moveHttp: false, moveMap: false);

        // act
        var moved = CompileMutationGroup(moveHttp, moveMap);

        // assert
        Assert.Equal("Mutation", moved.MutationType?.Name);
        Assert.Equal(children.ToString(), moved.ToString());
        Assert.Equal(
            (GetConnector(children, CreateSource).SourceSchema, GetConnector(children, LabelSource).SourceSchema),
            (GetConnector(moved, CreateSource).SourceSchema, GetConnector(moved, LabelSource).SourceSchema));
        Assert.Equal(
            (new SchemaCoordinate("UserMutation", "create"), new SchemaCoordinate("UserMutation", "label")),
            (GetAttachment(children, CreateSource), GetAttachment(children, LabelSource)));
        Assert.Equal(
            (moveHttp ? new SchemaCoordinate("Mutation", "user") : new SchemaCoordinate("UserMutation", "create"),
                moveMap ? new SchemaCoordinate("Mutation", "user") : new SchemaCoordinate("UserMutation", "label")),
            (GetAttachment(moved, CreateSource), GetAttachment(moved, LabelSource)));
    }

    [Theory]
    [InlineData("type Result DIRECTIVE { id: ID! }")]
    [InlineData("interface Result DIRECTIVE { id: ID! }")]
    [InlineData("union Result DIRECTIVE = Item")]
    public void Compile_Should_RetainTypeAttachment_When_HttpIsDeclaredOnALookupType(string resultType)
    {
        // arrange
        var schemaText = """
            enum fusion__Schema { CRM @fusion__schema_metadata(name: "crm_lookup", kind: "Http", label: "Query.item#0") }
            type Query { item: Item }
            type Item { id: ID! }
            """ + "\n" + resultType.Replace("DIRECTIVE", """
            @fusion__lookup(schema: CRM, key: "id", field: "find(id: ID!): Result", map: ["id"], internal: true)
            @fusion__http(schema: CRM, method: "GET", route: "/items/{$args.id}", selection: "{ id }")
            """, StringComparison.Ordinal);

        // act
        var attachment = GetAttachment(Compile(schemaText), "crm_lookup");

        // assert
        Assert.Equal(new SchemaCoordinate("Result"), attachment);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Compile_Should_NotUseAnAttachment_When_AConnectorSourceIsDeclaredMoreThanOnce(bool sameField)
    {
        // arrange
        const string first = "@fusion__map(schema: CRM, selection: \"first\")";
        const string duplicate = "@fusion__map(schema: CRM, selection: \"duplicate\")";
        var schemaText = $$"""
            enum fusion__Schema { CRM @fusion__schema_metadata(name: "crm_map", kind: "Map", label: "Query.first#0") }
            type Query {
              first: String {{first}} {{(sameField ? duplicate : "")}}
              second: String {{(sameField ? "" : duplicate)}}
            }
            """;

        // act
        var schema = Compile(schemaText);
        var connector = GetConnector(schema, "crm_map");
        var found = schema.TryGetConnectorAttachment("crm_map", out _);

        // assert
        var map = Assert.IsType<MapConnectorDefinition>(connector);
        Assert.Equal("first", map.Selection.Text);
        Assert.False(found);
    }

    [Fact]
    public void Compile_Should_PreserveConnectorValueEquality_When_RetainingAnAttachment()
    {
        // arrange
        var schema = CompileMutationGroup(moveHttp: false, moveMap: false);
        var connector = (MapConnectorDefinition)GetConnector(schema, LabelSource);

        // act
        var equivalent = new MapConnectorDefinition(
            connector.SourceSchema,
            connector.Requirements,
            connector.Selection);

        // assert
        Assert.Equal(equivalent, connector);
        Assert.Equal(equivalent.GetHashCode(), connector.GetHashCode());
    }

    [Fact]
    public void Compile_Should_NotFindAnAttachment_When_OnlySourceMetadataIsDeclared()
    {
        // arrange
        const string schemaText = """
            enum fusion__Schema { CRM @fusion__schema_metadata(name: "crm_map", kind: "Map", label: "Query.value#0") }
            type Query { value: String @fusion__field(schema: CRM) }
            """;

        // act
        var schema = Compile(schemaText);
        var found = schema.TryGetConnector("crm_map", out var connector);

        // assert
        Assert.False(found);
        Assert.Null(connector);
    }

    private static FusionSchemaDefinition CompileMutationGroup(bool moveHttp, bool moveMap)
    {
        const string http = """
            @fusion__http(schema: CRM_USER_MUTATION_CREATE_0, method: "POST", route: "/users", selection: "{ id }")
            """;
        const string map = """
            @fusion__map(schema: CRM_USER_MUTATION_LABEL_0, selection: "$args.value")
            """;

        return Compile($$"""
            enum fusion__Schema {
              CRM_USER_MUTATION_CREATE_0 @fusion__schema_metadata(name: "crm_UserMutation_create_0", kind: "Http", origin: "crm", label: "UserMutation.create#0")
              CRM_USER_MUTATION_LABEL_0 @fusion__schema_metadata(name: "crm_UserMutation_label_0", kind: "Map", origin: "crm", label: "UserMutation.label#0")
            }
            schema { query: Query mutation: Mutation }
            type Query { ping: Boolean }
            type Mutation {
              user: UserMutation
                @fusion__field(schema: CRM_USER_MUTATION_CREATE_0)
                @fusion__field(schema: CRM_USER_MUTATION_LABEL_0)
                {{(moveHttp ? http : "")}}
                {{(moveMap ? map : "")}}
            }
            type UserMutation {
              create(id: ID!): User @fusion__field(schema: CRM_USER_MUTATION_CREATE_0) {{(moveHttp ? "" : http)}}
              label(value: String!): String @fusion__field(schema: CRM_USER_MUTATION_LABEL_0) {{(moveMap ? "" : map)}}
            }
            type User { id: ID! @fusion__field(schema: CRM_USER_MUTATION_CREATE_0) }
            """);
    }

    private static FusionSchemaDefinition Compile(string schemaText)
        => FusionSchemaDefinition.Create(Utf8GraphQLParser.Parse(schemaText));

    private static ConnectorDefinition GetConnector(FusionSchemaDefinition schema, string source)
    {
        schema.TryGetConnector(source, out var connector);
        return connector!;
    }

    private static SchemaCoordinate? GetAttachment(FusionSchemaDefinition schema, string source)
    {
        if (schema.TryGetConnectorAttachment(source, out var attachment))
        {
            return attachment;
        }

        return null;
    }
}
