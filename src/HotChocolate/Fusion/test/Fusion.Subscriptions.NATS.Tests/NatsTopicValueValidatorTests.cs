namespace HotChocolate.Fusion.Subscriptions.NATS;

public sealed class NatsTopicValueValidatorTests
{
    [Theory]
    [InlineData("*")]
    [InlineData(">")]
    [InlineData("a*")]
    [InlineData("a\u0000b")]
    [InlineData("a\tb")]
    [InlineData("a\nb")]
    [InlineData("a\u001fb")]
    [InlineData("a b")]
    [InlineData("a\u007fb")]
    public void
        IsValidTopicValue_Should_ReturnFalse_When_ValueContainsWildcardWhitespaceOrControlCharacter(
            string value)
    {
        // arrange
        var validator = new NatsTopicValueValidator();

        // act
        var isValid = validator.IsValidTopicValue(value);

        // assert
        Assert.False(isValid);
    }

    [Theory]
    [InlineData("42")]
    [InlineData("a-b")]
    [InlineData("a.b")]
    public void
        IsValidTopicValue_Should_ReturnTrue_When_ValueHasNoWildcardWhitespaceOrControlCharacter(
            string value)
    {
        // arrange
        var validator = new NatsTopicValueValidator();

        // act
        var isValid = validator.IsValidTopicValue(value);

        // assert
        Assert.True(isValid);
    }
}
