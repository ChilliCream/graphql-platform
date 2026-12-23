using HotChocolate.Execution;
using HotChocolate.Tests;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate;

public sealed class IgnoreTests
{
    [Fact]
    public async Task IgnoreOutputField()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<Query>()
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Ignore_By_Name()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<QueryType>()
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    public class Query
    {
        public Bar GetBar() => new();
    }

    public class QueryType : ObjectType<Query>
    {
        protected override void Configure(IObjectTypeDescriptor<Query> descriptor)
        {
            descriptor.Field("bar").Ignore();
            descriptor.Field("foo").Resolve("foo");
        }
    }

    public class Bar
    {
        public string Baz { get; set; } = null!;

        [GraphQLIgnore]
        public (string X, string? Y) IgnoreThis() => default;
    }
}
