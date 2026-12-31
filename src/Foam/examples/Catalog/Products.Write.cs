using Foam;
using static Foam.Flow;

namespace Catalog;

public static partial class Products
{
    public static partial class Write
    {
        /// <summary>
        /// Adds a product using a resolved category.
        /// </summary>
        [Step]
        public readonly partial record struct Insert(string Name, Category Category)
        {
            /// <summary>
            /// Returns the newly added product.
            /// </summary>
            private Product Execute(CatalogStore store) => store.AddProduct(Name, Category);
        }

        /// <summary>
        /// Removes a writable product snapshot.
        /// </summary>
        [Step]
        public readonly partial record struct Remove([Requires<Writable>] Product Product)
        {
            /// <summary>
            /// Removes the product or reports that it changed.
            /// </summary>
            private Result<Unit> Execute(CatalogStore store)
                => store.TryRemoveProduct(Product) ? Ok() : Error(new ProductChanged(Product.Id));
        }

        /// <summary>
        /// Saves changes to a writable product snapshot.
        /// </summary>
        [Step]
        public readonly partial record struct Save([Requires<Writable>] Product Product, string Name, Category Category)
        {
            /// <summary>
            /// Returns the updated snapshot or reports that the product changed.
            /// </summary>
            private Result<Product> Execute(CatalogStore store)
                => store.TryUpdateProduct(Product, Name, Category, out var updated)
                    ? Ok(updated)
                    : Error(new ProductChanged(Product.Id));
        }
    }
}
