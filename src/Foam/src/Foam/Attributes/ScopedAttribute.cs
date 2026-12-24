namespace Foam;

/// <summary>
/// Resolves a resource from the nearest enclosing Provide scope.
/// </summary>
[AttributeUsage(AttributeTargets.Parameter)]
public sealed class ScopedAttribute : Attribute;
