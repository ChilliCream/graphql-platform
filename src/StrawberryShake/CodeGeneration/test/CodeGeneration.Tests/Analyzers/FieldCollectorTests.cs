using Microsoft.Extensions.DependencyInjection;
using HotChocolate.Execution;
using HotChocolate.Language;
using HotChocolate.StarWars;
using HotChocolate.Types;
using Path = HotChocolate.Path;

namespace StrawberryShake.CodeGeneration.Analyzers;

public sealed class FieldCollectorTests
{
    [Fact]
    public async Task Collect_First_Level_No_Fragments()
    {
        // arrange
        var schema =
            await new ServiceCollection()
                .AddStarWarsRepositories()
                .AddGraphQL()
                .AddStarWars()
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        var document =
            Utf8GraphQLParser.Parse(
                """
                {
                    hero(episode: NEW_HOPE) {
                        name
                        ... on Droid {
                            primaryFunction
                        }
                    }
                }
                """);

        var operation = document
            .Definitions
            .OfType<OperationDefinitionNode>()
            .First();

        // act
        var selectionSetVariants =
            new FieldCollector(schema, document)
                .CollectFields(operation.SelectionSet, schema.QueryType, Path.Root);

        // assert
        var field = Assert.Single(selectionSetVariants.ReturnType.Fields);
        Assert.Equal("hero", field.ResponseName);
    }

    [Fact]
    public async Task Collect_Second_Level_Fragments()
    {
        // arrange
        var schema =
            await new ServiceCollection()
                .AddStarWarsRepositories()
                .AddGraphQL()
                .AddStarWars()
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        var character = schema.Types.GetType<InterfaceType>("Character");

        var document =
            Utf8GraphQLParser.Parse(
                """
                {
                    hero(episode: NEW_HOPE) {
                        name
                        ... on Droid {
                            primaryFunction
                        }
                    }
                }
                """);

        var operation = document
            .Definitions
            .OfType<OperationDefinitionNode>()
            .First();

        var secondLevel = operation
            .SelectionSet
            .Selections
            .OfType<FieldNode>()
            .First();

        // act
        var selectionSetVariants =
            new FieldCollector(schema, document)
                .CollectFields(
                    secondLevel.SelectionSet!,
                    character,
                    Path.Root.Append("hero"));

        // assert
        var field = Assert.Single(selectionSetVariants.ReturnType.Fields);
        Assert.Equal("name", field.ResponseName);
        Assert.Equal("Character", selectionSetVariants.ReturnType.Type.Name);
        Assert.Equal("Human", selectionSetVariants.Variants[0].Type.Name);
        Assert.Equal("Droid", selectionSetVariants.Variants[1].Type.Name);

        var fragmentNode = Assert.Single(selectionSetVariants.Variants[1].FragmentNodes);
        Assert.Equal(FragmentKind.Inline, fragmentNode.Fragment.Kind);
    }
}
