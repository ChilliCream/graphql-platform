using HotChocolate.ApolloFederation.Types;
using HotChocolate.Execution;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.ApolloFederation.Directives;

public sealed class ExternalDirectiveTests : FederationTypesTestBase
{
    [Fact]
    public async Task AnnotateExternalToTypeFieldCodeFirst()
    {
        // arrange
        var schema = await new ServiceCollection()
            .AddGraphQL()
            .AddApolloFederation()
            .AddQueryType(o => o
                .Name("Query")
                .Field("entity")
                .Argument("id", a => a.Type<IntType>())
                .Type("User")
                .Resolve(_ => new { Id = 1 })
            )
            .AddObjectType(
                o =>
                {
                    o.Name("User")
                        .Key("id");
                    o.Field("id")
                        .Type<IntType>()
                        .Resolve(_ => 1);
                    o.Field("idCode")
                        .Type<StringType>()
                        .Resolve(_ => default)
                        .External();
                    o.Field("address")
                        .Type("Address")
                        .Resolve(_ => default)
                        .External();
                })
            .AddObjectType(
                o =>
                {
                    o.Name("Address");
                    o.External();
                    o.Field("street")
                        .Type<StringType>()
                        .Resolve(_ => default);
                    o.Field("city")
                        .Type<StringType>()
                        .Resolve(_ => default);
                })
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var query = schema.Types.GetType<ObjectType>("User");
        var address = schema.Types.GetType<ObjectType>("Address");

        // assert
        var idCodeDirective = Assert.Single(query.Fields["idCode"].Directives);
        Assert.Equal(FederationTypeNames.ExternalDirective_Name, idCodeDirective.Type.Name);
        var addressFieldDirective = Assert.Single(query.Fields["address"].Directives);
        Assert.Equal(FederationTypeNames.ExternalDirective_Name, addressFieldDirective.Type.Name);
        var addressTypeDirective = Assert.Single(address.Directives);
        Assert.Equal(FederationTypeNames.ExternalDirective_Name, addressTypeDirective.Type.Name);
        schema.MatchSnapshot();
    }

    [Fact]
    public async Task AnnotateExternalToTypeFieldAnnotationBased()
    {
        // arrange
        var schema = await new ServiceCollection()
            .AddGraphQL()
            .AddApolloFederation()
            .AddQueryType<Query>()
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var query = schema.Types.GetType<ObjectType>("User");
        var address = schema.Types.GetType<ObjectType>("Address");

        // assert
        var idCodeDirective = Assert.Single(query.Fields["idCode"].Directives);
        Assert.Equal(FederationTypeNames.ExternalDirective_Name, idCodeDirective.Type.Name);
        var addressFieldDirective = Assert.Single(query.Fields["address"].Directives);
        Assert.Equal(FederationTypeNames.ExternalDirective_Name, addressFieldDirective.Type.Name);
        var addressTypeDirective = Assert.Single(address.Directives);
        Assert.Equal(FederationTypeNames.ExternalDirective_Name, addressTypeDirective.Type.Name);
        schema.MatchSnapshot();
    }
}

public class Query
{
    public User GetEntity(int id) => null!;
}

public class User
{
    [Key]
    public int Id { get; set; }
    [External]
    public string IdCode { get; set; } = null!;
    [External]
    public Address Address { get; set; } = null!;
}

[External]
public class Address
{
    public string Street { get; } = null!;
    public string City { get; } = null!;
}
