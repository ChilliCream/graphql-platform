using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Options;

namespace HotChocolate.Fusion.Connectors;

public sealed class ConnectorFunctionNameTests
{
    [Theory]
    [InlineData("$(true)->fusion__x()", "fusion__x")]
    [InlineData("$(true)->fusion__apollo_coalesce($(null), $(null))", "fusion__apollo_coalesce")]
    [InlineData("$(true)->fusion__apollo_root()", "fusion__apollo_root")]
    public void Compose_Should_RejectReservedFunction_When_UsedInRequestBody(
        string mapping,
        string functionName)
    {
        // arrange
        var sdl = $$"""
            type Query {
                value: String @http(route: "https://example.com", body: "{{mapping}}", selection: "value")
            }
            """;
        var log = new CompositionLog();
        var composer = new SchemaComposer([new("crm", sdl)], new SchemaComposerOptions(), log);

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorFunctionNameReserved, entry.Code);
        Assert.Equal(LogSeverity.Error, entry.Severity);
        Assert.Equal(
            $"The function '{functionName}' is reserved and cannot be called in '@http body' on "
            + "'Query.value' in schema 'crm'.",
            entry.Message);
    }

    [Theory]
    [InlineData("$(true)->fusion__x()", "fusion__x")]
    [InlineData("$(true)->fusion__apollo_coalesce($(null), $(null))", "fusion__apollo_coalesce")]
    [InlineData("$(true)->fusion__apollo_root()", "fusion__apollo_root")]
    [InlineData("value->map(item => item->fusion__x())", "fusion__x")]
    public void Compose_Should_RejectReservedFunction_When_UsedInResponseSelection(
        string mapping,
        string functionName)
    {
        // arrange
        var sdl = $$"""
            type Query { value: String @map(selection: "{{mapping}}") }
            """;
        var log = new CompositionLog();
        var composer = new SchemaComposer([new("crm", sdl)], new SchemaComposerOptions(), log);

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorFunctionNameReserved, entry.Code);
        Assert.Equal("Query.value", entry.Coordinate?.ToString());
        Assert.Equal(
            $"The function '{functionName}' is reserved and cannot be called in '@map selection' on "
            + "'Query.value' in schema 'crm'.",
            entry.Message);
    }

    [Fact]
    public void Compose_Should_RejectOrderedApolloMerge_When_AuthoredSelectionClaimsFields()
    {
        // arrange
        const string sdl = """
            type Query { user: User @map(selection: "$({})->fusion__apollo_merge({ id: $(1) })") }
            type User { id: ID }
            """;
        var log = new CompositionLog();
        var composer = new SchemaComposer([new("crm", sdl)], new SchemaComposerOptions(), log);

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorFunctionNameReserved, entry.Code);
        Assert.Equal(
            "The function 'fusion__apollo_merge' is reserved and cannot be called in '@map selection' "
            + "on 'Query.user' in schema 'crm'.",
            entry.Message);
    }

    [Theory]
    [InlineData("https://example.com/{$(true)->fusion__x()}", "fixed", "'@http route'")]
    [InlineData("https://example.com", "{$(true)->fusion__x()}", "'@http headers.value' for header 'X-Test'")]
    public void Compose_Should_RejectReservedFunction_When_UsedInRequestTemplate(
        string route,
        string header,
        string place)
    {
        // arrange
        var sdl = $$"""
            type Query {
                value: String @http(
                    route: "{{route}}"
                    headers: [{ name: "X-Test", value: "{{header}}" }]
                    selection: "value"
                )
            }
            """;
        var log = new CompositionLog();
        var composer = new SchemaComposer([new("crm", sdl)], new SchemaComposerOptions(), log);

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorFunctionNameReserved, entry.Code);
        Assert.Equal(
            $"The function 'fusion__x' is reserved and cannot be called in {place} on "
            + "'Query.value' in schema 'crm'.",
            entry.Message);
    }

    [Theory]
    [InlineData("require")]
    [InlineData("is")]
    public void Compose_Should_RejectReservedFunction_When_UsedInConnectorArgumentMapping(
        string directive)
    {
        // arrange
        var sdl = $$"""
            type Query {
                value(id: ID @{{directive}}(field: "$(true)->fusion__x()")): String
                    @map(selection: "value")
            }
            """;
        var log = new CompositionLog();
        var composer = new SchemaComposer([new("crm", sdl)], new SchemaComposerOptions(), log);

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsFailure);
        var entry = Assert.Single(log);
        Assert.Equal(LogEntryCodes.ConnectorFunctionNameReserved, entry.Code);
        Assert.Equal("Query.value(id:)", entry.Coordinate?.ToString());
    }

    [Theory]
    [InlineData("require")]
    [InlineData("is")]
    public void Compose_Should_ReportReservedArgumentFunction_When_AnotherSelectionIsMalformed(
        string directive)
    {
        // arrange
        var sdl = $$"""
            type Query {
                bad: String @http(route: "/bad", selection: "{")
                value(id: ID @{{directive}}(field: "$(true)->fusion__x()")): String
                    @map(selection: "value")
            }
            """;
        var log = new CompositionLog();
        var composer = new SchemaComposer([new("crm", sdl)], new SchemaComposerOptions(), log);

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsFailure);
        Assert.Collection(
            log,
            entry => Assert.Equal(LogEntryCodes.ConnectorRouteNotAbsolute, entry.Code),
            entry =>
            {
                Assert.Equal(LogEntryCodes.ConnectorFunctionNameReserved, entry.Code);
                Assert.Equal("Query.value(id:)", entry.Coordinate?.ToString());
            });
    }

    [Theory]
    [InlineData("values->first()")]
    [InlineData("value")]
    [InlineData("fusion__x")]
    [InlineData("$(\\\"->fusion__x()\\\")")]
    public void Compose_Should_Succeed_When_MappingsDoNotCallReservedFunctions(string mapping)
    {
        // arrange
        var sdl = $$"""
            type Query {
                value: String @http(
                    route: "https://example.com/->fusion__x()"
                    body: "{{mapping}}"
                    selection: "{{mapping}}"
                )
            }
            """;
        var log = new CompositionLog();
        var composer = new SchemaComposer([new("crm", sdl)], new SchemaComposerOptions(), log);

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsSuccess);
        Assert.Empty(log);
    }
}
