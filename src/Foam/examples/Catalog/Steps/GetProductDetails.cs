using Foam;
using static Catalog.Steps;

namespace Catalog;

/// <summary>
/// Looks up a product and its category.
/// </summary>
[Step]
public sealed partial record GetProductDetails(int Id)
{
    /// <summary>
    /// Builds the plan for reading both records and projecting their details.
    /// </summary>
    private IStep<ProductDetails> Execute()
        => from product in GetProductById(Id)
           from category in GetCategoryById(product.CategoryId)
           select new ProductDetails(product.Id, product.Name, category.Id, category.Name, product.IsWritable);
}
