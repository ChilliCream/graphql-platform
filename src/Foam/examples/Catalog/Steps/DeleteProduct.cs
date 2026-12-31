using Foam;

namespace Catalog;

/// <summary>
/// Deletes a writable product.
/// </summary>
[Step]
public sealed partial record DeleteProduct(int Id)
{
    /// <summary>
    /// Builds the plan for loading, checking and removing the same product snapshot.
    /// </summary>
    private IStep<Unit> Execute()
        => Products
            .GetById(Id)
            .Do(product => Products.CanWrite(product))
            .Then(product => Products.Write.Remove(product));
}
