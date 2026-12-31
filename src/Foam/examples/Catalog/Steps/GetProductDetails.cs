using Foam;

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
        => from product in Products.GetById(Id)
           from category in Categories.GetById(product.CategoryId)
           select new ProductDetails(product.Id, product.Name, category.Id, category.Name, product.IsWritable);
}
