namespace Catalog;

internal sealed class ProductInputFilter : IEndpointFilter
{
    public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var input = context.Arguments.OfType<ProductInput>().FirstOrDefault();
        if (input is not null
            && (string.IsNullOrWhiteSpace(input.Name) || input.CategoryId <= 0))
        {
            return ValueTask.FromResult<object?>(TypedResults.BadRequest(new InvalidProduct()));
        }

        return next(context);
    }
}
