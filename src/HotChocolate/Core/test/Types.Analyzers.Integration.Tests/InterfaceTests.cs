using HotChocolate.Execution;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Types;

public sealed class InterfaceTests
{
    [Fact]
    public async Task Ensure_Interface_Resolvers_Are_ParallelExecutable()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddIntegrationTestTypes()
                .AddPagingArguments()
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(
            schema.Types.GetType<ObjectType>("Book")
                .Fields["kind"]
                .IsParallelExecutable,
            "Interface resolvers should be parallel executable");
    }

    [Fact]
    public async Task InterfaceType_Should_ApplyRuntimeTypeAttributes_When_TypeClassHasAttributes()
    {
        // arrange
        var schema = await new ServiceCollection()
            .AddGraphQLServer()
            .AddIntegrationTestTypes()
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var type = schema.Types.GetType<InterfaceType>("ITaggedProbe");

        // assert
        type.ToString().MatchInlineSnapshot(
            """
            interface ITaggedProbe @tag(name: "generated") @tag(name: "runtime") {
              name: String!
            }
            """);
    }
}
