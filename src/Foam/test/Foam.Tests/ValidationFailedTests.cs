using System.Collections.Immutable;

namespace Foam.Tests;

public sealed class ValidationFailedTests
{
    [Fact]
    public void Equals_Should_CompareTheErrorsInOrder()
    {
        // arrange
        var failed = new ValidationFailed([1, "b"]);

        // act
        var same = new ValidationFailed([1, "b"]);
        var reordered = new ValidationFailed(["b", 1]);
        var shorter = new ValidationFailed([1]);

        // assert
        Assert.True(failed == same);
        Assert.Equal(failed.GetHashCode(), same.GetHashCode());
        Assert.False(failed.Equals(reordered));
        Assert.False(failed.Equals(shorter));
        Assert.False(failed.Equals(null));
    }

    [Fact]
    public void ToString_Should_ListTheErrors()
    {
        // arrange
        var failed = new ValidationFailed([1, "b"]);

        // act
        var text = failed.ToString();

        // assert
        Assert.Equal("ValidationFailed { Errors = [1, b] }", text);
    }

    [Fact]
    public void Constructor_Should_Throw_When_TheErrorsAreNotAUsableList()
    {
        // arrange
        ImmutableArray<object>[] lists = [default, [], [1, null!]];

        foreach (var errors in lists)
        {
            // act
            var error = Assert.Throws<ArgumentException>(() => new ValidationFailed(errors));

            // assert
            Assert.Equal("errors", error.ParamName);
        }
    }

    [Fact]
    public void ToFailure_Should_Throw_When_NoFailureWasAdded()
    {
        // arrange
        var errors = default(ValidationErrors);

        // act
        var hasErrors = errors.HasErrors;

        // assert
        Assert.False(hasErrors);
        Assert.Throws<ArgumentException>(() => errors.ToFailure());
    }
}
