namespace Catalog;

/// <summary>
/// The product was updated or deleted after it was read.
/// </summary>
public sealed record ProductChanged(int ProductId);
