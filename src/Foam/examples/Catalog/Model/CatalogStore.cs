using System.Diagnostics.CodeAnalysis;

namespace Catalog;

/// <summary>
/// Stores in-memory products and the catalog's fixed categories.
/// </summary>
public sealed class CatalogStore
{
    private readonly object _gate = new();
    private readonly Dictionary<int, Product> _products = new()
    {
        [1] = new(1, "Notebook", 1, true),
        [2] = new(2, "Desk Lamp", 2, false)
    };
    private readonly Dictionary<int, Category> _categories = new()
    {
        [1] = new(1, "Stationery")
    };
    private int _lastProductId = 2;

    /// <summary>
    /// Returns a snapshot of the products in ID order.
    /// </summary>
    public Product[] GetProducts()
    {
        lock (_gate)
        {
            return _products.Values.OrderBy(product => product.Id).ToArray();
        }
    }

    /// <summary>
    /// Returns the product with the supplied ID, or null if it is missing.
    /// </summary>
    public Product? FindProduct(int id)
    {
        lock (_gate)
        {
            return _products.GetValueOrDefault(id);
        }
    }

    /// <summary>
    /// Returns the category with the supplied ID, or null if it is missing.
    /// </summary>
    public Category? FindCategory(int id) => _categories.GetValueOrDefault(id);

    /// <summary>
    /// Adds a writable product with a new ID.
    /// </summary>
    public Product AddProduct(string name, Category category)
    {
        lock (_gate)
        {
            var product = new Product(checked(++_lastProductId), name, category.Id, true);
            _products.Add(product.Id, product);
            return product;
        }
    }

    /// <summary>
    /// Updates a product only if the supplied snapshot is still current.
    /// </summary>
    public bool TryUpdateProduct(
        Product product,
        string name,
        Category category,
        [NotNullWhen(true)] out Product? updated)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_products.GetValueOrDefault(product.Id), product))
            {
                updated = null;
                return false;
            }

            updated = product with { Name = name, CategoryId = category.Id };
            _products[product.Id] = updated;
            return true;
        }
    }

    /// <summary>
    /// Removes a product only if the supplied snapshot is still current.
    /// </summary>
    public bool TryRemoveProduct(Product product)
    {
        lock (_gate)
        {
            return ReferenceEquals(_products.GetValueOrDefault(product.Id), product)
                && _products.Remove(product.Id);
        }
    }
}
