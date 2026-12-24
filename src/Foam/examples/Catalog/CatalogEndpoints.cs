using Foam;
using static Catalog.Steps;

namespace Catalog;

internal static class CatalogEndpoints
{
    public static void MapRoutes(WebApplication app)
    {
        app.MapGet("/products", (CatalogStore store) => store.GetProducts());
        app.MapGet("/products/{id:int}", GetProductAsync);
        app.MapGet("/products/{id:int}/details", GetProductDetailsAsync);
        app.MapGet("/categories/{id:int}", GetCategoryAsync);
        app.MapPost("/products", CreateProductAsync);
        app.MapPut("/products/{id:int}", UpdateProductAsync);
        app.MapDelete("/products/{id:int}", DeleteProductAsync);
    }

    private static async Task<IResult> GetProductAsync(
        int id,
        IStepExecutor executor,
        CancellationToken cancellationToken)
        => await executor.ExecuteAsync(GetProductById(id), cancellationToken) switch
        {
            Product product => Results.Ok(product),
            ProductNotFound error => ProductMissing(error)
        };

    private static async Task<IResult> GetCategoryAsync(
        int id,
        IStepExecutor executor,
        CancellationToken cancellationToken)
        => await executor.ExecuteAsync(GetCategoryById(id), cancellationToken) switch
        {
            Category category => Results.Ok(category),
            CategoryNotFound error => Results.NotFound(
                new { code = "category_not_found", categoryId = error.CategoryId })
        };

    private static async Task<IResult> GetProductDetailsAsync(
        int id,
        IStepExecutor executor,
        CancellationToken cancellationToken)
        => await executor.ExecuteAsync(GetProductDetails(id), cancellationToken) switch
        {
            ProductDetails details => Results.Ok(details),
            ProductNotFound error => ProductMissing(error),
            CategoryNotFound error => CategoryMissing(error)
        };

    private static async Task<IResult> CreateProductAsync(
        ProductInput input,
        IStepExecutor executor,
        CancellationToken cancellationToken)
    {
        var name = input.Name?.Trim();
        if (string.IsNullOrEmpty(name) || input.CategoryId <= 0)
        {
            return InvalidProduct();
        }

        return await executor.ExecuteAsync(CreateProduct(name, input.CategoryId), cancellationToken) switch
        {
            Product product => Results.Created($"/products/{product.Id}", product),
            CategoryNotFound error => CategoryMissing(error)
        };
    }

    private static async Task<IResult> UpdateProductAsync(
        int id,
        ProductInput input,
        IStepExecutor executor,
        CancellationToken cancellationToken)
    {
        var name = input.Name?.Trim();
        if (string.IsNullOrEmpty(name) || input.CategoryId <= 0)
        {
            return InvalidProduct();
        }

        return await executor.ExecuteAsync(UpdateProduct(id, name, input.CategoryId), cancellationToken) switch
        {
            Product product => Results.Ok(product),
            ProductNotFound error => ProductMissing(error),
            AccessDenied error => ProductReadOnly(error),
            CategoryNotFound error => CategoryMissing(error),
            ProductChanged error => ProductConflict(error)
        };
    }

    private static async Task<IResult> DeleteProductAsync(
        int id,
        IStepExecutor executor,
        CancellationToken cancellationToken)
        => await executor.ExecuteAsync(DeleteProduct(id), cancellationToken) switch
        {
            Unit => Results.NoContent(),
            ProductNotFound error => ProductMissing(error),
            AccessDenied error => ProductReadOnly(error),
            ProductChanged error => ProductConflict(error)
        };

    private static IResult InvalidProduct()
        => Results.BadRequest(new { code = "invalid_product", message = "Supply a name and a positive category ID." });

    private static IResult ProductMissing(ProductNotFound error)
        => Results.NotFound(new { code = "product_not_found", productId = error.ProductId });

    private static IResult CategoryMissing(CategoryNotFound error)
        => Results.Conflict(new { code = "category_not_found", categoryId = error.CategoryId });

    private static IResult ProductReadOnly(AccessDenied error)
        => Results.Json(
            new { code = "access_denied", productId = error.ProductId },
            statusCode: StatusCodes.Status403Forbidden);

    private static IResult ProductConflict(ProductChanged error)
        => Results.Conflict(new { code = "product_changed", productId = error.ProductId });
}
