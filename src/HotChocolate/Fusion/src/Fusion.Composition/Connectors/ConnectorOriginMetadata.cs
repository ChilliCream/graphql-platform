namespace HotChocolate.Fusion.Connectors;

/// <summary>
/// Records the connector a generated source schema was split from: the authored connector
/// schema, the field that carries the connector directive, or only the type for a connector
/// on a type, and the position of the connector among the connectors of the field or the type.
/// </summary>
internal sealed class ConnectorOriginMetadata
{
    public ConnectorOriginMetadata(
        string schemaName,
        string typeName,
        string? fieldName,
        int index,
        string? label)
    {
        ArgumentException.ThrowIfNullOrEmpty(schemaName);
        ArgumentException.ThrowIfNullOrEmpty(typeName);

        if (fieldName is not null)
        {
            ArgumentException.ThrowIfNullOrEmpty(fieldName);
        }

        ArgumentOutOfRangeException.ThrowIfNegative(index);

        SchemaName = schemaName;
        TypeName = typeName;
        FieldName = fieldName;
        Index = index;
        Label = label;
    }

    /// <summary>
    /// Gets the name of the authored connector schema.
    /// </summary>
    public string SchemaName { get; }

    /// <summary>
    /// Gets the name of the type that declares the connected field, or the type that carries
    /// the connector for a connector on a type.
    /// </summary>
    public string TypeName { get; }

    /// <summary>
    /// Gets the name of the connected field, or <c>null</c> for a connector on a type.
    /// </summary>
    public string? FieldName { get; }

    /// <summary>
    /// Gets the zero-based position of the connector among the connectors of the field, or
    /// among the connectors of the type for a connector on a type.
    /// </summary>
    public int Index { get; }

    /// <summary>
    /// Gets the coordinate of the connector, <c>Type.field#index</c>, or <c>Type#index</c> for
    /// a connector on a type.
    /// </summary>
    public string Coordinate
        => FieldName is null ? $"{TypeName}#{Index}" : $"{TypeName}.{FieldName}#{Index}";

    /// <summary>
    /// Gets the id of the Apollo <c>@connect</c> directive, or <c>null</c> if it declares none.
    /// </summary>
    public string? Label { get; }
}
