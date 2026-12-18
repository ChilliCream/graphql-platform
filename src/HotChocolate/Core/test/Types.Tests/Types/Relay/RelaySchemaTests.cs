using HotChocolate.Execution;
using HotChocolate.Resolvers;
using HotChocolate.Tests;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Types.Relay;

public sealed class RelaySchemaTests
{
    [Fact]
    public async Task AddGlobalObjectIdentification_Node_Field_On_Query_Exists()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<QueryType>()
            .AddGlobalObjectIdentification()
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task AddGlobalObjectIdentification_Without_Nodes_Field()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<QueryType>()
            .AddGlobalObjectIdentification(o => o.AddNodesField = false)
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task AddGlobalObjectIdentification_Mark_Node_Field_As_Lookup()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<QueryType>()
            .AddGlobalObjectIdentification(o => o.MarkNodeFieldAsLookup = true)
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task AddGlobalObjectIdentification_Do_Not_Mark_Node_Field_As_Lookup()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<QueryType>()
            .AddGlobalObjectIdentification(o => o.MarkNodeFieldAsLookup = false)
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task AddGlobalObjectIdentification_Without_Node_Field()
    {
        // arrange
        var builder = new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<QueryType>()
            .AddGlobalObjectIdentification(o => o.AddNodeField = false);

        // act
        var schema = await builder.BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        // assert
        schema.ToString().MatchSnapshot();
    }

    [Fact]
    public async Task AddGlobalObjectIdentification_Without_Node_And_Nodes_Fields()
    {
        // arrange
        var builder = new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<QueryType>()
            .AddGlobalObjectIdentification(o =>
            {
                o.AddNodeField = false;
                o.AddNodesField = false;
            });

        // act
        var schema = await builder.BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        // assert
        schema.ToString().MatchSnapshot();
    }

    [Fact]
    public async Task AddGlobalObjectIdentification_Without_Node_Field_MarkNodeFieldAsLookup_Is_NoOp()
    {
        // arrange
        var builder = new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<QueryType>()
            .AddGlobalObjectIdentification(o =>
            {
                o.AddNodeField = false;
                o.MarkNodeFieldAsLookup = true;
            });

        // act
        var schema = await builder.BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        // assert
        schema.ToString().MatchSnapshot();
    }

    [Fact]
    public async Task AddQueryFieldToMutationPayloads_QueryField_On_MutationPayload_Exists()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<QueryType>()
            .AddMutationType<Mutation>()
            .AddQueryFieldToMutationPayloads()
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task AddQueryFieldToMutationPayloads_With_Extensions()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<QueryType>()
            .AddMutationType(d => d.Name("Mutation"))
            .AddTypeExtension<MutationExtension>()
            .AddQueryFieldToMutationPayloads()
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task AddQueryFieldToMutationPayloads_With_Different_FieldName()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<QueryType>()
            .AddMutationType<Mutation>()
            .AddQueryFieldToMutationPayloads(o => o.QueryFieldName = "rootQuery")
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task AddQueryFieldToMutationPayloads_With_Different_PayloadPredicate()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<QueryType>()
            .AddMutationType<Mutation2>()
            .AddQueryFieldToMutationPayloads(
                o => o.MutationPayloadPredicate = type => type.Name.EndsWith("Result"))
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task AddQueryFieldToMutationPayloads_Refetch_SomeId()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<QueryType>()
            .AddMutationType<Mutation>()
            .AddQueryFieldToMutationPayloads()
            .AddGlobalObjectIdentification()
            .ExecuteRequestAsync(
                "mutation { foo { query { some { id } } } }",
                cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task AddQueryFieldToMutationPayloads_Refetch_SomeId_With_Query_Inst()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<Query>()
            .AddMutationType<Mutation>()
            .AddQueryFieldToMutationPayloads()
            .AddGlobalObjectIdentification()
            .ExecuteRequestAsync(
                "mutation { foo { query { some { id } } } }",
                cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Relay_ShouldReturnNonNullError_When_IdIsNull()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType(d => d
                .Field("user")
                .Type<UserType>()
                .Resolve(_ => new User { Name = "TEST" }))
            .AddGlobalObjectIdentification()
            .ExecuteRequestAsync(
                "query { user { id name } } ",
                cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    public class User
    {
        public string? Id { get; set; }

        public required string Name { get; set; }
    }

    public class UserType : ObjectType<User>
    {
        protected override void Configure(IObjectTypeDescriptor<User> descriptor)
        {
            descriptor
                .ImplementsNode()
                .IdField(f => f.Id)
                .ResolveNode(ResolveNode);
        }

        private Task<User?> ResolveNode(IResolverContext context, string? id)
        {
            return Task.FromResult<User?>(new User { Name = "TEST" });
        }
    }

    public class QueryType : ObjectType
    {
        protected override void Configure(IObjectTypeDescriptor descriptor)
        {
            descriptor
                .Field("some")
                .Type<SomeType>()
                .Resolve(new object());
        }
    }

    public class SomeType : ObjectType
    {
        protected override void Configure(IObjectTypeDescriptor descriptor)
        {
            descriptor
                .Name("Some")
                .ImplementsNode()
                .ResolveNode<object?>((_, _) => Task.FromResult<object?>(new object()));

            descriptor
                .Field("id")
                .Type<NonNullType<IdType>>()
                .Resolve("bar");
        }
    }

    public class Query
    {
        public Some GetSome() => new();
    }

    [Node]
    public class Some
    {
        public string Id => "some";

        public static Some GetSome(string id) => new();
    }

    public class Mutation
    {
        public FooPayload Foo() => new();
    }

    public class Mutation2
    {
        public BazPayload Baz() => new();

        public BarResult Bar() => new();
    }

    [ExtendObjectType("Mutation")]
    public class MutationExtension
    {
        public FooPayload Foo() => new();
    }

    public class FooPayload;

    public class BazPayload
    {
        public string? Some { get; set; }
    }

    public class BarResult;
}
