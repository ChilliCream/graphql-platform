using Foam;
using static Foam.Flow;

namespace Catalog;

/// <summary>
/// Removes a writable product snapshot.
/// </summary>
[Step]
public readonly partial record struct RemoveProduct([Requires<Writable>] Product Product)
{
    /// <summary>
    /// Removes the product or reports that it changed.
    /// </summary>
    private Result<Unit> Execute(CatalogStore store)
        => store.TryRemoveProduct(Product) ? Ok() : Error(new ProductChanged(Product.Id));
}
