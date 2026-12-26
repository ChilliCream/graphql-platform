using Foam;
using static Catalog.Steps;

namespace Catalog;

/// <summary>
/// Creates a product in an existing category.
/// </summary>
[Step]
public sealed partial record CreateProduct(string Name, int CategoryId)
{
    /// <summary>
    /// Builds the plan for looking up a category and inserting a product.
    /// </summary>
    private IStep<Product> Execute()
        => from category in GetCategoryById(CategoryId)
           from product in InsertProduct(Name, category)
           select product;
}
