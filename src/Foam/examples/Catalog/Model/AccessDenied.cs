namespace Catalog;

/// <summary>
/// The specified product is read-only.
/// </summary>
public sealed record AccessDenied(int ProductId);
