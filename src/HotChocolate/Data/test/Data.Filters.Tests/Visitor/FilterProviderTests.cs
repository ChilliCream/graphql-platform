using HotChocolate.Data.Filters.Expressions;
using HotChocolate.Types.Descriptors;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Data.Filters;

public sealed class FilterProviderTests
{
    [Fact]
    public void Complete_Should_Throw_When_ProviderInScopeIsNotInitializedByConvention()
    {
        // arrange
        var provider = new QueryableFilterProvider(
            descriptor => descriptor.AddFieldHandler(QueryableStringEqualsHandler.Create));
        var context = ConventionContext.Create(
            "custom",
            new ServiceCollection().BuildServiceProvider(),
            DescriptorContext.Create());
        provider.Initialize(context);

        // act
        var exception = Assert.Throws<SchemaException>(() => provider.Complete(context));

        // assert
        var error = Assert.Single(exception.Errors);
        Assert.Equal(
            "The filter provider 'HotChocolate.Data.Filters.Expressions.QueryableFilterProvider' "
                + "in scope 'custom' was not initialized by a convention. It is only valid to "
                + "register a provider over a FilterConvention",
            error.Message);
    }
}
