using HotChocolate.Utilities;

namespace HotChocolate.Types.Directives;

public sealed class SpeccedDirectiveTypeTests : TypeTestBase
{
    [Fact]
    public void EnsureSkipDirectiveIsAvailable()
    {
        // arrange
        var schema = CreateSchema(_ => { });

        // act
        var directive =
            schema.DirectiveTypes.FirstOrDefault(
                t => t.Name.EqualsOrdinal("skip"));

        // assert
        Assert.NotNull(directive);
        Assert.IsType<SkipDirectiveType>(directive);
        Assert.Equal("skip", directive.Name);
        var argument = Assert.Single(directive.Arguments);
        Assert.Equal("if", argument.Name);
        var nonNullType = Assert.IsType<NonNullType>(argument.Type);
        Assert.IsType<BooleanType>(nonNullType.NullableType);
        Assert.Collection(directive.Locations.AsEnumerable(),
            t => Assert.Equal(DirectiveLocation.Field, t),
            t => Assert.Equal(DirectiveLocation.FragmentSpread, t),
            t => Assert.Equal(DirectiveLocation.InlineFragment, t));
    }

    [Fact]
    public void EnsureIncludeDirectiveIsAvailable()
    {
        // arrange
        var schema = CreateSchema(_ => { });

        // act
        var directive =
            schema.DirectiveTypes.FirstOrDefault(
                t => t.Name.EqualsOrdinal("include"));

        // assert
        Assert.NotNull(directive);
        Assert.IsType<IncludeDirectiveType>(directive);
        Assert.Equal("include", directive.Name);
        var argument = Assert.Single(directive.Arguments);
        Assert.Equal("if", argument.Name);
        var nonNullType = Assert.IsType<NonNullType>(argument.Type);
        Assert.IsType<BooleanType>(nonNullType.NullableType);
        Assert.Collection(directive.Locations.AsEnumerable(),
            t => Assert.Equal(DirectiveLocation.Field, t),
            t => Assert.Equal(DirectiveLocation.FragmentSpread, t),
            t => Assert.Equal(DirectiveLocation.InlineFragment, t));
    }
}
