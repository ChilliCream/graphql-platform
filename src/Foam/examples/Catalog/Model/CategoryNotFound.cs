namespace Catalog;

/// <summary>
/// No category has the requested ID.
/// </summary>
public sealed record CategoryNotFound(int CategoryId);
