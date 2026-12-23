using HotChocolate.Types.Descriptors;

namespace HotChocolate.Data.Filters;

public sealed class FilterConventionDescriptorTests
{
    [Fact]
    public void MaxAllowedListOperationDepth_Should_Throw_When_DepthIsLessThanOne()
    {
        // arrange
        var descriptor = FilterConventionDescriptor.New(DescriptorContext.Create(), scope: null);

        // act
        void Action() => descriptor.MaxAllowedListOperationDepth(0);

        // assert
        var exception = Assert.Throws<ArgumentOutOfRangeException>(Action);
        Assert.Equal(
            "The maximum list operation depth must be greater than zero. "
            + "(Parameter 'maxAllowedListOperationDepth')"
            + Environment.NewLine
            + "Actual value was 0.",
            exception.Message);
    }
}
