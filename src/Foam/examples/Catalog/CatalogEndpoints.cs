using Foam;
using static Catalog.Steps;

namespace Catalog;

internal static class CatalogEndpoints
{
    public static void MapRoutes(WebApplication app)
    {
        app.MapError((ProductNotFound error) => TypedResults.NotFound(new ProductMissing(error.ProductId)));
        app.MapError((CategoryNotFound error) => TypedResults.Conflict(new CategoryMissing(error.CategoryId)));
        app.MapError(
            (AccessDenied error) =>
                TypedResults.Json(new ProductReadOnly(error.ProductId), statusCode: StatusCodes.Status403Forbidden));
        app.MapError((ProductChanged error) => TypedResults.Conflict(new ProductConflict(error.ProductId)));

        app.MapGet("/products", (CatalogStore store) => store.GetProducts());
        app.MapGet("/products/{id:int}", (int id) => GetProductById(id));
        app.MapGet("/products/{id:int}/details", (int id) => GetProductDetails(id));
        app.MapGet("/categories/{id:int}", (int id) => GetCategoryById(id))
            .MapError((CategoryNotFound error) => TypedResults.NotFound(new CategoryMissing(error.CategoryId)));
        app.MapPost("/products", CreateProductAsync).AddEndpointFilter<ProductInputFilter>();
        app.MapPut(
                "/products/{id:int}",
                (int id, ProductInput input) => UpdateProduct(id, input.Name!.Trim(), input.CategoryId))
            .AddEndpointFilter<ProductInputFilter>();
        app.MapDelete("/products/{id:int}", (int id) => DeleteProduct(id));
    }

    private static async Task<IResult> CreateProductAsync(
        ProductInput input,
        IStepExecutor executor,
        CancellationToken cancellationToken)
        => await executor.ExecuteAsync(CreateProduct(input.Name!.Trim(), input.CategoryId), cancellationToken) switch
        {
            Product product => TypedResults.Created($"/products/{product.Id}", product),
            CategoryNotFound error => TypedResults.Conflict(new CategoryMissing(error.CategoryId))
        };
}
