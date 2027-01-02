using Foam;
using static Foam.Flow;

namespace Catalog;

public static partial class Categories
{
    /// <summary>
    /// Looks up a category by ID.
    /// </summary>
    [Step]
    public readonly partial record struct GetById(int Id)
    {
        /// <summary>
        /// Returns the category or reports that it is missing.
        /// </summary>
        private Result<Category> Execute(CatalogStore store)
            => store.FindCategory(Id) is { } category ? Ok(category) : Error(new CategoryNotFound(Id));
    }
}
