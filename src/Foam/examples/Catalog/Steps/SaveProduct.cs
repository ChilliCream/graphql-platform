using Foam;
using static Foam.Flow;

namespace Catalog;

/// <summary>
/// Saves changes to a writable product snapshot.
/// </summary>
[Step]
public readonly partial record struct SaveProduct([Requires<Writable>] Product Product, string Name, Category Category)
{
    /// <summary>
    /// Returns the updated snapshot or reports that the product changed.
    /// </summary>
    private Result<Product> Execute(CatalogStore store)
        => store.TryUpdateProduct(Product, Name, Category, out var updated)
            ? Ok(updated)
            : Error(new ProductChanged(Product.Id));
}
