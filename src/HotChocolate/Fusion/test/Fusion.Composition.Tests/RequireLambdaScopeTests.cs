using System.Collections.Immutable;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Rewriters;
using static HotChocolate.Fusion.CompositionTestHelper;

namespace HotChocolate.Fusion;

public sealed class RequireLambdaScopeTests
{
    [Fact]
    public void Parse_Should_TreatBareOffsetAsEnum_When_UsedAsFunctionArgument()
    {
        // arrange
        const string map = "addresses->filter(a => a.active->eq(true))->size()->eq(offset)";

        // act
        var selection = FieldSelectionMapParser.Parse(map);

        // assert
        var call = Assert.IsType<FunctionCallNode>(selection);
        var argument = Assert.IsType<EnumValueNode>(Assert.Single(call.Arguments));
        Assert.Equal("offset", argument.Value);
    }

    [Fact]
    public void Compose_Should_ValidateLambdaAgainstElement_When_RequirementFiltersAddresses()
    {
        // arrange
        const string map = "{ match: addresses->filter(a => a.active->eq(true))->size()->eq(1), offset: offset }";

        // act
        var (result, log) = ComposeSourceSchemas(CreateSources(map));

        // assert
        Assert.True(result.IsSuccess, string.Join("\n", log));
        var dependencies = ValueSelectionToSelectionSetRewriter.Rewrite([FieldSelectionMapParser.Parse(map)]);
        dependencies.ToString(indented: false).MatchInlineSnapshot("""
            { addresses { active } offset }
            """);
    }

    [Fact]
    public void Compose_Should_ResolveOuterBinding_When_NestedLambdaExits()
    {
        // arrange
        const string map =
            "{ match: addresses->filter(a => a.tags->filter(t => t.selected->eq(a.active))"
            + "->size()->eq(a.rank))->size()->eq(1), offset: offset }";

        // act
        var (result, log) = ComposeSourceSchemas(CreateSources(map));

        // assert
        Assert.True(result.IsSuccess, string.Join("\n", log));
    }

    [Fact]
    public void Compose_Should_UseParentField_When_ParameterNameIsReusedOutsideLambda()
    {
        // arrange
        const string map = "{ match: addresses->filter(offset => offset.active)->size()->eq(1), offset: offset }";

        // act
        var (result, log) = ComposeSourceSchemas(CreateSources(map));

        // assert
        Assert.True(result.IsSuccess, string.Join("\n", log));
    }

    [Theory]
    [InlineData(
        "{ match: addresses->filter(a => a.missing->eq(true))->size()->eq(1), offset: offset }",
        "The field 'missing' does not exist on the type 'Address'.")]
    [InlineData(
        "{ match: addresses->filter(offset => offset.active)->size()->eq(1), offset: missing }",
        "The field 'missing' does not exist on the type 'User'.")]
    [InlineData(
        "{ match: addresses->filter(a => a.active)->size()->eq(1), offset: localOffset }",
        "The required field 'User.localOffset' must not be served by the requiring source schema 'B'.")]
    public void Compose_Should_ReportInvalidFields_When_RequirementSelectsInvalidFields(
        string map,
        string expectedError)
    {
        // arrange
        var sources = CreateSources(map);

        // act
        var (result, log) = ComposeSourceSchemas(sources);

        // assert
        Assert.False(result.IsSuccess);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.RequireInvalidFields, entry.Code);
        Assert.Equal([expectedError], (ImmutableArray<string>)entry.Extensions["errors"]!);
    }

    private static SourceSchemaText[] CreateSources(string map)
        =>
        [
            new("A", """
                type Query {
                    user: User
                    userById(id: ID!): User @lookup @internal
                }

                type User @key(fields: "id") {
                    id: ID!
                    addresses: [Address!]!
                    offset: Int!
                }

                type Address {
                    active: Boolean!
                    rank: Int!
                    tags: [Tag!]!
                }

                type Tag {
                    selected: Boolean!
                }
                """),
            new("B", $$"""
                type Query {
                    userById(id: ID!): User @lookup @internal
                }

                type User @key(fields: "id") {
                    id: ID!
                    localOffset: Int!
                    result(input: AddressInput @require(field: "{{map}}")): Boolean
                }

                input AddressInput {
                    match: Boolean
                    offset: Int!
                }
                """)
        ];
}
