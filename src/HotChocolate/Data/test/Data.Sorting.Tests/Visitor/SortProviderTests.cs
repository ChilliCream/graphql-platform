using HotChocolate.Data.Sorting.Expressions;
using HotChocolate.Types.Descriptors;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Data.Sorting;

public sealed class SortProviderTests
{
    [Theory]
    [InlineData(
        null,
        "The sort provider 'HotChocolate.Data.Sorting.Expressions.QueryableSortProvider' "
            + "was not initialized by a convention. It is only valid to register a provider "
            + "over a SortConvention")]
    [InlineData(
        "custom",
        "The sort provider 'HotChocolate.Data.Sorting.Expressions.QueryableSortProvider' "
            + "in scope 'custom' was not initialized by a convention. It is only valid to "
            + "register a provider over a SortConvention")]
    public void Complete_Should_Throw_When_ProviderIsNotInitializedByConvention(
        string? scope,
        string expectedMessage)
    {
        // arrange
        var provider = new QueryableSortProvider(
            descriptor =>
            {
                descriptor.AddOperationHandler(QueryableAscendingSortOperationHandler.Create);
                descriptor.AddFieldHandler(QueryableDefaultSortFieldHandler.Create);
            });
        var context = ConventionContext.Create(
            scope,
            new ServiceCollection().BuildServiceProvider(),
            DescriptorContext.Create());
        provider.Initialize(context);

        // act
        var exception = Assert.Throws<SchemaException>(() => provider.Complete(context));

        // assert
        var error = Assert.Single(exception.Errors);
        Assert.Equal(expectedMessage, error.Message);
    }
}
