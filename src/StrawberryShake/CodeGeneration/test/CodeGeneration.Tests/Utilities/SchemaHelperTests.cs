using HotChocolate.Language;
using HotChocolate.Types;
using StrawberryShake.CodeGeneration.Extensions;

namespace StrawberryShake.CodeGeneration.Utilities;

public sealed class SchemaHelperTests
{
    [Fact]
    public void LoadGitHubSchema()
    {
        // arrange
        var schemaSdl = FileResource.Open("GitHub.graphql");
        const string extensionsSdl = """extend schema @key(fields: "id")""";

        // act
        var schema =
            SchemaHelper.Load(
                [
                    new("GitHub.graphql", Utf8GraphQLParser.Parse(schemaSdl)),
                    new("GitHub.extensions.graphql", Utf8GraphQLParser.Parse(extensionsSdl))
                ]);

        // assert
        var scalarType = schema.Types.GetType<ScalarType>("X509Certificate");

        Assert.Equal(
            "global::System.String",
            scalarType.GetSerializationType());

        Assert.Equal(
            "global::System.String",
            scalarType.GetRuntimeType());
    }

    [Theory]
    [InlineData("Duration")]
    [InlineData("Guid")]
    [InlineData("TimeSpan")]
    [InlineData("URI")]
    [InlineData("Uri")]
    [InlineData("URL")]
    [InlineData("Url")]
    [InlineData("UUID")]
    [InlineData("Uuid")]
    public void Load_Should_UseSchemaType_When_ObjectTypeIsNamedLikeDefaultScalar(string typeName)
    {
        // arrange
        var schemaSdl =
            $$"""
            type Query {
                value: {{typeName}}
            }

            type {{typeName}} {
                amount: Int
            }
            """;

        // act
        var schema = SchemaHelper.Load(
            [new("schema.graphql", Utf8GraphQLParser.Parse(schemaSdl))]);

        // assert
        var objectType = Assert.IsType<ObjectType>(schema.Types[typeName]);
        Assert.Same(objectType, schema.QueryType.Fields["value"].Type);
    }

    [Theory]
    [InlineData(
        "type Query { value: Uri } enum Uri { A B }",
        TypeKind.Enum)]
    [InlineData(
        "type Query { value(arg: Uri): String } input Uri { path: String }",
        TypeKind.InputObject)]
    [InlineData(
        "type Query { value: Uri } interface Uri { path: String } "
        + "type Link implements Uri { path: String }",
        TypeKind.Interface)]
    [InlineData(
        "type Query { value: Uri } union Uri = Link type Link { path: String }",
        TypeKind.Union)]
    public void Load_Should_UseSchemaType_When_NonObjectTypeIsNamedLikeDefaultScalar(
        string schemaSdl,
        TypeKind kind)
    {
        // act
        var schema = SchemaHelper.Load(
            [new("schema.graphql", Utf8GraphQLParser.Parse(schemaSdl))]);

        // assert
        Assert.Equal(kind, schema.Types["Uri"].Kind);
    }
}
