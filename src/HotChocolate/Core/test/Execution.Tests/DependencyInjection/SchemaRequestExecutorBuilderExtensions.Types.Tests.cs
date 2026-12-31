using Microsoft.Extensions.DependencyInjection;
using HotChocolate.Types;

namespace HotChocolate.Execution.DependencyInjection;

public sealed class SchemaRequestExecutorBuilderExtensionsTypesTests
{
    [Fact]
    public async Task AddObjectType_TIsSchemaType()
    {
        (await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await new ServiceCollection()
                    .AddGraphQL()
                    .AddQueryType()
                    .AddObjectType<ObjectType>()
                    .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)))
            .Message
            .MatchSnapshot();
    }

    [Fact]
    public async Task AddObjectType_Configure_TIsSchemaType()
    {
        (await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await new ServiceCollection()
                    .AddGraphQL()
                    .AddQueryType()
                    .AddObjectType<ObjectType>(_ => { })
                    .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)))
            .Message
            .MatchSnapshot();
    }

    [Fact]
    public async Task AddInterfaceType_TIsSchemaType()
    {
        (await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await new ServiceCollection()
                    .AddGraphQL()
                    .AddQueryType()
                    .AddInterfaceType<ObjectType>()
                    .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)))
            .Message
            .MatchSnapshot();
    }

    [Fact]
    public async Task AddInterfaceType_Configure_TIsSchemaType()
    {
        (await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await new ServiceCollection()
                    .AddGraphQL()
                    .AddQueryType()
                    .AddInterfaceType<ObjectType>(_ => { })
                    .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)))
            .Message
            .MatchSnapshot();
    }

    [Fact]
    public async Task AddUnionType_TIsSchemaType()
    {
        (await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await new ServiceCollection()
                    .AddGraphQL()
                    .AddQueryType()
                    .AddUnionType<ObjectType>()
                    .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)))
            .Message
            .MatchSnapshot();
    }

    [Fact]
    public async Task AddUnionType_Configure_TIsSchemaType()
    {
        (await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await new ServiceCollection()
                    .AddGraphQL()
                    .AddQueryType()
                    .AddObjectType<ObjectType>(_ => { })
                    .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)))
            .Message
            .MatchSnapshot();
    }

    [Fact]
    public async Task AddEnumType_TIsSchemaType()
    {
        (await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await new ServiceCollection()
                    .AddGraphQL()
                    .AddQueryType()
                    .AddEnumType<ObjectType>()
                    .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)))
            .Message
            .MatchSnapshot();
    }

    [Fact]
    public async Task AddEnumType_Configure_TIsSchemaType()
    {
        (await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await new ServiceCollection()
                    .AddGraphQL()
                    .AddQueryType()
                    .AddEnumType<ObjectType>(_ => { })
                    .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)))
            .Message
            .MatchSnapshot();
    }

    [Fact]
    public async Task AddInputObjectType_TIsSchemaType()
    {
        (await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await new ServiceCollection()
                    .AddGraphQL()
                    .AddQueryType()
                    .AddInputObjectType<ObjectType>()
                    .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)))
            .Message
            .MatchSnapshot();
    }

    [Fact]
    public async Task AddInputObjectType_Configure_TIsSchemaType()
    {
        (await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await new ServiceCollection()
                    .AddGraphQL()
                    .AddQueryType()
                    .AddInputObjectType<ObjectType>(_ => { })
                    .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)))
            .Message
            .MatchSnapshot();
    }
}
