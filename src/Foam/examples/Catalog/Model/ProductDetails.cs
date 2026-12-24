namespace Catalog;

/// <summary>
/// A product snapshot with the name of its category.
/// </summary>
public sealed record ProductDetails(int Id, string Name, int CategoryId, string CategoryName, bool IsWritable);
