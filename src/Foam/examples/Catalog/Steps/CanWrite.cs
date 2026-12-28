using Foam;
using static Foam.Flow;

namespace Catalog;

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
