using Microsoft.Extensions.DependencyInjection;
using HotChocolate.Execution;
using HotChocolate.Language;
using HotChocolate.StarWars;
using HotChocolate.Utilities;
using StrawberryShake.CodeGeneration.Utilities;

namespace StrawberryShake.CodeGeneration.Analyzers;

public sealed class DocumentAnalyzerTests
{
    [Fact]
    public async Task One_Document_One_Op_One_Field_No_Fragments()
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
                    new(Utf8GraphQLParser.Parse(
                        """extend scalar String @runtimeType(name: "Abc")"""))
                ]);

        var document =
            Utf8GraphQLParser.Parse(
                """
                query GetHero {
                    hero(episode: NEW_HOPE) {
                        name
                    }
                }
                """);

        // act
        var clientModel =
            DocumentAnalyzer
                .New()
                .SetSchema(schema)
                .AddDocument(document)
                .Analyze();

        // assert
        Assert.Empty(clientModel.InputObjectTypes);

        var leafType = Assert.Single(clientModel.LeafTypes);
        Assert.Equal("String", leafType.Name);
        Assert.Equal("Abc", leafType.RuntimeType);

        var operation = Assert.Single(clientModel.Operations);
        Assert.Equal("IGetHero", operation.ResultType.Name);

        var implementation = Assert.Single(operation.GetImplementations(operation.ResultType));
        Assert.Equal("GetHero", implementation.Name);

        var fieldResultType = operation.GetFieldResultType(
            operation.ResultType.Fields.Single().SyntaxNode);
        Assert.Equal("IGetHero_Hero", fieldResultType.Name);
    }

    [Fact(Skip = "We need to reimplement defer for the client.")]
    public async Task One_Fragment_One_Deferred_Fragment()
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
                    new(Utf8GraphQLParser.Parse(
                        """extend scalar String @runtimeType(name: "Abc")""")),
                    new(Utf8GraphQLParser.Parse(
                        "extend schema @key(fields: \"id\")"))
                ]);

        var document =
            Utf8GraphQLParser.Parse(
                """
                query GetHero {
                    hero(episode: NEW_HOPE) {
                        ... HeroName
                        ... HeroAppearsIn @defer(label: "HeroAppearsIn")
                    }
                }

                fragment HeroName on Character {
                    name
                }

                fragment HeroAppearsIn on Character {
                    appearsIn
                }
                """);

        // act
        var clientModel =
            DocumentAnalyzer
                .New()
                .SetSchema(schema)
                .AddDocument(document)
                .Analyze();

        // assert
        var human = clientModel.OutputTypes.First(t => t.Name.EqualsOrdinal("GetHero_Hero_Human"));
        Assert.Single(human.Fields);

        Assert.True(
            human.Deferred.ContainsKey("HeroAppearsIn"),
            "Human does not contain deferred model `HeroAppearsIn`.");

        var field = Assert.Single(human.Deferred["HeroAppearsIn"].Class.Fields);
        Assert.Equal("AppearsIn", field.Name);
    }
}
