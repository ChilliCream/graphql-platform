using Foam;
using static Foam.Flow;

namespace Catalog;

/// <summary>
/// Looks up a product by ID.
/// </summary>
[Step]
public readonly partial record struct GetProductById(int Id)
{
    /// <summary>
    /// Returns the product snapshot or reports that it is missing.
    /// </summary>
    private Result<Product> Execute(CatalogStore store)
        => store.FindProduct(Id) is { } product
            ? Ok(product)
            : Error(new ProductNotFound(Id));
}
