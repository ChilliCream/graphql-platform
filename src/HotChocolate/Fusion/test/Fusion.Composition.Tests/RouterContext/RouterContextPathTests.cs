using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Options;

namespace HotChocolate.Fusion.RouterContext;

public sealed class RouterContextPathTests
{
    [Theory]
    [InlineData("$.'max orders'.limit", true)]
    [InlineData("$.'quo\\'te\\\\d'", true)]
    [InlineData("$.'say \"hi\"'", true)]
    [InlineData("$.\"it's\"", true)]
    [InlineData("$.''", false)]
    [InlineData("$.'open", false)]
    [InlineData("$.'bad\\escape'", false)]
    [InlineData("$.'quoted'tail", false)]
    [InlineData("$.\"mixed'", false)]
    [InlineData("$.\"escaped\\'quote\"", false)]
    public void IsValid_Should_ValidateQuotedSegments_When_PathUsesSingleOrDoubleQuotes(string path, bool expected)
    {
        // act
        var isValid = RouterContextPath.IsValid(path);

        // assert
        Assert.Equal(expected, isValid);
    }

    [Fact]
    public void Compose_Should_ReportInvalidPath_When_RouterContextPathHasUnclosedQuote()
    {
        // arrange
        const string schema =
            """
            type Query { ping: String }

            input ShopContext @routerContext {
                tenant: String @fromRouterContext(path: "$.'open")
            }
            """;
        var log = new CompositionLog();
        var composer = new SchemaComposer([new SourceSchemaText("A", schema)], new SchemaComposerOptions(), log);

        // act
        var result = composer.Compose();

        // assert
        Assert.True(result.IsFailure);
        var error = Assert.Single(log);
        Assert.Equal(
            "The path '$.'open' of the '@fromRouterContext' directive on the router context field "
            + "'ShopContext.tenant' is invalid. A path is '$' optionally followed by '.name' "
            + "segments, where a segment can be quoted with single or double quotes, and must "
            + "not contain functions, wildcards or indexes.",
            error.Message);
    }
}
