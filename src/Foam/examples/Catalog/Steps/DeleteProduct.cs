using Foam;
using static Catalog.Steps;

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
        => GetProductById(Id).Do(product => CanWrite(product)).Then(product => RemoveProduct(product));
}
