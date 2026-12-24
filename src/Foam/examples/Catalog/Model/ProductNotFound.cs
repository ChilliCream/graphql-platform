namespace Catalog;

/// <summary>
/// No product has the requested ID.
/// </summary>
public sealed record ProductNotFound(int ProductId);
