using System.Collections.Immutable;
using HotChocolate.Fusion.Logging;
using HotChocolate.Language;
using HotChocolate.Types.Mutable;
using static HotChocolate.Fusion.CompositionTestHelper;

namespace HotChocolate.Fusion;

public sealed class RequireProjectionReceiverTests
{
    [Theory]
    [InlineData("addresses[zip]->first()", "String!")]
    [InlineData("addresses[zip]->last()", "String!")]
    [InlineData("addresses[zip]->size()", "Int")]
    [InlineData("addresses[zip]", "[String!]!")]
    [InlineData("addresses[zip]->filter(z => z->eq(z))->first()", "String!")]
    [InlineData("addresses[zip]->filter(z => z->eq(z))->last()", "String!")]
    [InlineData("addresses[zip]->filter(z => z->eq(z))->size()", "Int")]
    [InlineData("addresses[zip]->filter(z => z->eq(z))->filter(z => z->eq(z))->first()", "String!")]
    [InlineData("addresses[{ zip: zip }]->filter(a => a.zip->eq(a.zip))->size()", "Int")]
    public void Compose_Should_SelectAddressDependencies_When_RequirementProjectsZip(
        string map,
        string argumentType)
    {
        // arrange
        var sources = CreateSources(map, argumentType);

        // act
        var (result, log) = ComposeSourceSchemas(sources);

        // assert
        Assert.True(result.IsSuccess, string.Join("\n", log));
        var user = (MutableObjectTypeDefinition)result.Value.Types["User"];
        var requires = Assert.Single(user.Fields["summary"].Directives["fusion__requires"]);
        var dependencies = Assert.IsType<StringValueNode>(requires.Arguments["requirements"]).Value;
        Utf8GraphQLParser.Parse($"{{ {dependencies} }}").ToString(indented: false).MatchInlineSnapshot("""
            { addresses { zip } }
            """);
    }

    [Theory]
    [InlineData("addresses[id]->first()", "ID!", "The field 'id' does not exist on the type 'Address'.")]
    [InlineData("addresses[id]->size()", "Int", "The field 'id' does not exist on the type 'Address'.")]
    [InlineData("addresses[zip]->first()", "Int!", "The field 'zip' is of type 'String!' instead of the expected input type 'Int!'.")]
    [InlineData("addresses[zip]->last()", "Int!", "The field 'zip' is of type 'String!' instead of the expected input type 'Int!'.")]
    [InlineData("addresses[zip]->filter(z => z.missing->eq(true))->size()", "Int", "Expected the parent type of field 'missing' to be a complex type but received 'String!'.")]
    [InlineData("addresses[active]->filter(a => a.missing)->size()", "Int", "Expected the parent type of field 'missing' to be a complex type but received 'Boolean!'.")]
    [InlineData("addresses[contacts[zip]]->filter(z => z.missing)->size()", "Int", "Expected the parent type of field 'missing' to be a complex type but received '[String!]'.")]
    [InlineData("addresses[zip]->filter(z => z->eq(z))->first()", "Int!", "The field 'zip' is of type 'String!' instead of the expected input type 'Int!'.")]
    [InlineData("addresses[zip]->filter(z => z->eq(z))->last()", "Int!", "The field 'zip' is of type 'String!' instead of the expected input type 'Int!'.")]
    [InlineData("addresses[zip]->filter(z => z->eq(z))->filter(z => z->eq(z))->first()", "Int!", "The field 'zip' is of type 'String!' instead of the expected input type 'Int!'.")]
    [InlineData("addresses[zip]", "String!", "Expected a list input type but found 'String!'.")]
    [InlineData("address[zip]->first()", "String!", "The field 'address' does not return a composite type and cannot have subselections.")]
    [InlineData("codes[zip]->first()", "String!", "The field 'codes' does not return a composite type and cannot have subselections.")]
    [InlineData("localAddresses[zip]->first()", "String!", "The required field 'User.localAddresses' must not be served by the requiring source schema 'B'.")]
    public void Compose_Should_ReportInvalidFields_When_RequirementHasAnInvalidProjection(
        string map,
        string argumentType,
        string expectedError)
    {
        // arrange
        var sources = CreateSources(map, argumentType);

        // act
        var (result, log) = ComposeSourceSchemas(sources);

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log, e => e.Code == LogEntryCodes.RequireInvalidFields);
        Assert.Equal([expectedError], (ImmutableArray<string>)entry.Extensions["errors"]!);
    }

    [Fact]
    public void Compose_Should_RestoreDestinationType_When_ProjectionIsFollowedByAnInputField()
    {
        // arrange
        var sources = CreateSources("{ count: addresses[zip]->size(), zip: addresses[active]->first() }", "SummaryInput");

        // act
        var (result, log) = ComposeSourceSchemas(sources);

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.RequireInvalidFields, entry.Code);
        Assert.Equal(
            ["The field 'active' is of type 'Boolean!' instead of the expected input type 'String!'."],
            (ImmutableArray<string>)entry.Extensions["errors"]!);
    }

    [Fact]
    public void Compose_Should_RejectFunction_When_ListProjectionIsInLookupMap()
    {
        // arrange
        var source = new SourceSchemaText("A", """
            type Query {
                user: User
                userByZip(zip: String! @is(field: "addresses[zip]->first()")): User @lookup @internal
            }
            type User { addresses: [Address!]! }
            type Address { zip: String! }
            """);

        // act
        var (result, log) = ComposeSourceSchemas([source]);

        // assert
        Assert.False(result.IsSuccess);
        Assert.Equal(
            "'first()' is not allowed in @is (A, Query.userByZip(zip:), 1:17): a lookup map cannot call functions.",
            Assert.Single(log).Message);
    }

    [Fact]
    public void Compose_Should_PreserveLambdaDependencies_When_FilteringThenCountingAddresses()
    {
        // arrange
        var sources = CreateSources("addresses->filter(a => a.active->eq(a.enabled))->size()", "Int");

        // act
        var (result, log) = ComposeSourceSchemas(sources);

        // assert
        Assert.True(result.IsSuccess, string.Join("\n", log));
        var user = (MutableObjectTypeDefinition)result.Value.Types["User"];
        var requires = Assert.Single(user.Fields["summary"].Directives["fusion__requires"]);
        var dependencies = Assert.IsType<StringValueNode>(requires.Arguments["requirements"]).Value;
        Utf8GraphQLParser.Parse($"{{ {dependencies} }}").ToString(indented: false).MatchInlineSnapshot("""
            { addresses { enabled active } }
            """);
    }

    [Fact]
    public void Compose_Should_ReportInvalidFields_When_UsingTheSeparateCallPathContinuation()
    {
        // arrange
        var sources = CreateSources("addresses->first().zip", "String");

        // act
        var (result, log) = ComposeSourceSchemas(sources);

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.RequireInvalidFields, entry.Code);
        Assert.Equal(
            ["The field 'zip' does not exist on the type 'User'."],
            (ImmutableArray<string>)entry.Extensions["errors"]!);
    }

    private static SourceSchemaText[] CreateSources(string map, string argumentType)
        =>
        [
            new("A", """
                type Query { user: User }
                type User @key(fields: "id") {
                    id: ID!
                    addresses: [Address!]!
                    address: Address!
                    codes: [String!]!
                    rank: Int!
                }
                type Address { zip: String! active: Boolean! enabled: Boolean! contacts: [Contact!]! }
                type Contact { zip: String! }
                """),
            new("B", $$"""
                type Query { userById(id: ID!): User @lookup @internal }
                type User @key(fields: "id") {
                    id: ID!
                    localAddresses: [LocalAddress!]!
                    summary(zip: {{argumentType}} @require(field: {{new StringValueNode(map)}})): String
                }
                type LocalAddress { zip: String! }
                input SummaryInput { count: Int zip: String! }
                """)
        ];
}
