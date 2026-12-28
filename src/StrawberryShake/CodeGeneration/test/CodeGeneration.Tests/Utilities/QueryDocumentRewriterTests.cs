using HotChocolate.Execution;
using HotChocolate.Language;
using HotChocolate.Language.Utilities;
using HotChocolate.StarWars;
using HotChocolate.Validation;
using Microsoft.Extensions.DependencyInjection;

namespace StrawberryShake.CodeGeneration.Utilities;

public sealed class QueryDocumentRewriterTests
{
    private const string ActivitySchema =
        """
        type Query { items: [Activity!]! }
        interface Activity { id: ID!, name: String! }
        type Session implements Activity { id: ID!, name: String!, duration: Int }
        """;

    [Theory]
    [InlineData("name")]
    [InlineData("id")]
    [InlineData("alias: id")]
    [InlineData("id @skip(if: true)")]
    public void Rewrite_Should_SelectSharedKey_When_InterfaceHasAdditionalImplementations(string selection)
    {
        // arrange
        var schema = SchemaHelper.Load(
        [
            new(Utf8GraphQLParser.Parse(ActivitySchema + "\ntype Note implements Activity { id: ID!, name: String! }")),
            new(Utf8GraphQLParser.Parse("extend schema @key(fields: \"id\")"))
        ]);
        var serverSchema = SchemaHelper.Load([new(Utf8GraphQLParser.Parse(ActivitySchema))]);
        var document = Utf8GraphQLParser.Parse($"{{ items {{ {selection} ... on Session {{ duration }} }} }}");
        var validator = DocumentValidatorBuilder.New().AddDefaultRules().Build();

        // act
        var rewritten = QueryDocumentRewriter.Rewrite(document, schema);

        // assert
        Assert.Empty(validator.Validate(serverSchema, rewritten).Errors);
        var operation = rewritten.Definitions.OfType<OperationDefinitionNode>().Single();
        var items = operation.SelectionSet.Selections.OfType<FieldNode>().Single();
        Assert.Single(items.SelectionSet!.Selections.OfType<FieldNode>(),
            f => f is { Alias: null, Directives.Count: 0 } && f.Name.Value == "id");
    }

    [Theory]
    [InlineData("ID", "ID!")]
    [InlineData("[ID]!", "[ID!]!")]
    public void Rewrite_Should_KeepConcreteKeys_When_KeyFieldNullabilityDiffers(
        string interfaceKeyType,
        string concreteKeyType)
    {
        // arrange
        var schema = SchemaHelper.Load(
        [
            new(Utf8GraphQLParser.Parse(
                $$"""
                type Query { items: [Activity!]! }
                interface Activity { id: {{interfaceKeyType}} }
                type Session implements Activity { id: {{concreteKeyType}} }
                type Note implements Activity { id: {{concreteKeyType}} }
                """)),
            new(Utf8GraphQLParser.Parse("extend schema @key(fields: \"id\")"))
        ]);
        var document = Utf8GraphQLParser.Parse("{ items { ... on Session { id } } }");
        var validator = DocumentValidatorBuilder.New().AddDefaultRules().Build();

        // act
        var rewritten = QueryDocumentRewriter.Rewrite(document, schema);

        // assert
        Assert.Empty(validator.Validate(schema, rewritten).Errors);
        var operation = rewritten.Definitions.OfType<OperationDefinitionNode>().Single();
        var items = operation.SelectionSet.Selections.OfType<FieldNode>().Single();
        var note = Assert.Single(items.SelectionSet!.Selections.OfType<InlineFragmentNode>(),
            f => f.TypeCondition?.Name.Value == "Note");
        Assert.Equal("id", Assert.Single(note.SelectionSet.Selections.OfType<FieldNode>()).Name.Value);
    }

    [Fact]
    public void Rewrite_Should_KeepConcreteKeys_When_ImplementationOverridesSharedKey()
    {
        // arrange
        var schema = SchemaHelper.Load(
        [
            new(Utf8GraphQLParser.Parse(ActivitySchema + "\ntype Note implements Activity { id: ID!, name: String! }")),
            new(Utf8GraphQLParser.Parse(
                """
                extend schema @key(fields: "id")
                extend type Note @key(fields: "name")
                """))
        ]);
        var document = Utf8GraphQLParser.Parse("{ items { __typename } }");

        // act
        var rewritten = QueryDocumentRewriter.Rewrite(document, schema);

        // assert
        rewritten.Print().MatchInlineSnapshot(
            """
            {
              items {
                __typename
                ... on Session {
                  id
                }
                ... on Note {
                  name
                }
              }
            }
            """);
    }

    [Fact]
    public async Task GetReturnTypeName()
    {
        // arrange
        var schema =
            await new ServiceCollection()
                .AddStarWarsRepositories()
                .AddGraphQL()
                .AddStarWars()
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema =
            SchemaHelper.Load(
                [
                    new(schema.ToSyntaxNode()),
                    new(Utf8GraphQLParser.Parse("extend schema @key(fields: \"id\")"))
                ]);

        var document =
            Utf8GraphQLParser.Parse(
                """
                query GetHero {
                    hero(episode: NEW_HOPE) @returns(fragment: "Hero") {
                        ... Characters
                    }
                }

                fragment Characters on Character {
                    ... Human
                    ... Droid
                }

                fragment Hero on Character {
                    name
                }

                fragment Human on Human {
                    ... Hero
                    homePlanet
                }

                fragment Droid on Droid {
                    ... Hero
                    primaryFunction
                }
                """);

        // act
        document = QueryDocumentRewriter.Rewrite(document, schema);

        // assert
        document.Print().MatchSnapshot();
    }
}
