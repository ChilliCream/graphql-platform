using HotChocolate.Utilities;

namespace HotChocolate;

public sealed class NameUtilsTests
{
    [Theory]
    [InlineData("1Bar")]
    [InlineData("$Bar")]
    [InlineData("1_Bar")]
    [InlineData("B/ar")]
    [InlineData("B+ar")]
    [InlineData("Łar")]
    [InlineData("Bŗar")]
    [InlineData("Bİar")]
    public void InvalidName(string name)
    {
        var message = Assert.Throws<ArgumentException>(() => name.EnsureGraphQLName()).Message;
        Assert.Equal(
            $"'{name}' is not a valid GraphQL name.{Environment.NewLine}"
            + $"https://spec.graphql.org/September2025/#sec-Names{Environment.NewLine}"
            + " (Parameter 'name')",
            message.ReplaceLineEndings());
    }

    [Theory]
    [InlineData("_1Bar")]
    [InlineData("Bar")]
    [InlineData("_Bar")]
    [InlineData("Bar123")]
    [InlineData("Bar_123")]
    [InlineData("ABCDEFGHIJKLMNOPQRSTUVWXYZ")]
    [InlineData("abcdefghijklmnopqrstuvwxyz")]
    [InlineData("_1234567890")]
    public void ValidName(string name)
    {
        name.EnsureGraphQLName();
    }

    [Theory]
    [InlineData("Łar", "_ar")]
    [InlineData("Bŗar", "B_ar")]
    [InlineData("Bİar", "B_ar")]
    public void MakeValidGraphQLName_Should_ReplaceTheCharacter_When_ItIsNotAnAsciiNameCharacter(
        string name,
        string expected)
    {
        // act
        var result = NameUtils.MakeValidGraphQLName(name);

        // assert
        Assert.Equal(expected, result);
    }
}
