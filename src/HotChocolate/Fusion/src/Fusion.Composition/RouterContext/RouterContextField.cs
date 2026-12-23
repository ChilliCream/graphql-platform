using HotChocolate.Language;

namespace HotChocolate.Fusion.RouterContext;

/// <summary>
/// A field of a router context type.
/// </summary>
/// <param name="Name">The name of the field.</param>
/// <param name="Type">The type of the field.</param>
/// <param name="DefaultValue">The default value of the field, or <c>null</c> when it has none.</param>
/// <param name="Binding">
/// The binding of the field, or <c>null</c> for a field of a nested router context type.
/// </param>
/// <param name="Owner">The owner that declares the field.</param>
internal sealed record RouterContextField(
    string Name,
    ITypeNode Type,
    IValueNode? DefaultValue,
    RouterContextBinding? Binding,
    RouterContextOwner Owner);
