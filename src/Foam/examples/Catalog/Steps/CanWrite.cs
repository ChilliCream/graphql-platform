using Foam;
using static Foam.Flow;

namespace Catalog;

/// <summary>
/// Checks whether a product snapshot allows writes.
/// </summary>
[Step]
public readonly partial record struct CanWrite([Proves<Writable>] Product Product)
{
    /// <summary>
    /// Establishes the writable condition or reports that the product is read-only.
    /// </summary>
    private Result<Unit> Execute()
        => Product.IsWritable ? Ok() : Error(new AccessDenied(Product.Id));
}
