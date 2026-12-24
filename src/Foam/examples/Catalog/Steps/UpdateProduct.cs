using Foam;
using static Catalog.Steps;

namespace Catalog;

/// <summary>
/// Updates a writable product using an existing category.
/// </summary>
[Step]
public sealed partial record UpdateProduct(int Id, string Name, int CategoryId)
{
    /// <summary>
    /// Builds the plan for loading, checking and updating the same product snapshot.
    /// </summary>
    private IStep<Product> Execute()
        => from product in GetProductById(Id)
            where CanWrite(product)
           from category in GetCategoryById(CategoryId)
           from updated in SaveProduct(product, Name, category)
           select updated;
}
