using Foam;
using static Foam.Flow;

namespace Catalog;

public static partial class Products
{
    /// <summary>
    /// Marks a product snapshot that passed the catalog's write check.
    /// </summary>
    private sealed class Writable;

    /// <summary>
    /// Looks up a product by ID.
    /// </summary>
    [Step]
    public readonly partial record struct GetById(int Id)
    {
        /// <summary>
        /// Returns the product snapshot or reports that it is missing.
        /// </summary>
        private Result<Product> Execute(CatalogStore store)
            => store.FindProduct(Id) is { } product ? Ok(product) : Error(new ProductNotFound(Id));
    }

    /// <summary>
    /// Checks whether a product snapshot allows writes.
    /// </summary>
    [Step]
    public sealed partial record CanWrite([Ensures<Writable>] Product Product)
    {
        private static bool IsWritable([Proves<Writable>] Product product) => product.IsWritable;

        /// <summary>
        /// Establishes the writable condition or reports that the product is read-only.
        /// </summary>
        private IStep<Unit> Execute() => IsWritable(Product) ? Ok() : Error(new AccessDenied(Product.Id));
    }
}
