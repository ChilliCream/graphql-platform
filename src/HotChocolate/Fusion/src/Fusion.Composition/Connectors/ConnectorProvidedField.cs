using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Connectors;

/// <summary>
/// A field that the selection of a connector provides.
/// </summary>
internal sealed class ConnectorProvidedField(
    ITypeDefinition type,
    MutableComplexTypeDefinition declaringType,
    MutableOutputFieldDefinition field,
    ConnectorProvidedField? parent)
{
    /// <summary>
    /// Gets the type that the selection was read on. It differs from <see cref="DeclaringType"/>
    /// when the type is abstract.
    /// </summary>
    public ITypeDefinition Type { get; } = type;

    /// <summary>
    /// Gets the type that declares the field.
    /// </summary>
    public MutableComplexTypeDefinition DeclaringType { get; } = declaringType;

    /// <summary>
    /// Gets the provided field.
    /// </summary>
    public MutableOutputFieldDefinition Field { get; } = field;

    /// <summary>
    /// Gets the provided field that this field is selected under, or <c>null</c> when the field
    /// is selected on the type the connected field returns.
    /// </summary>
    public ConnectorProvidedField? Parent { get; } = parent;
}
