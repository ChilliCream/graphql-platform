using Foam;

namespace Catalog;

/// <summary>
/// Adds a product using a resolved category.
/// </summary>
[Step]
public readonly partial record struct InsertProduct(string Name, Category Category)
{
    /// <summary>
    /// Returns the newly added product.
    /// </summary>
    private Product Execute(CatalogStore store) => store.AddProduct(Name, Category);
}
