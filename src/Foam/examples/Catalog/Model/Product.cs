namespace Catalog;

/// <summary>
/// A snapshot of a catalog product and its write policy.
/// </summary>
public sealed record Product(int Id, string Name, int CategoryId, bool IsWritable);
