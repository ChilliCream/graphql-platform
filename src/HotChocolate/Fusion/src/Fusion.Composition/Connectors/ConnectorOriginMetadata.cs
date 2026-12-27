namespace HotChocolate.Fusion.Connectors;

/// <summary>
/// Records the connector a generated source schema was split from: the authored connector
/// schema, the field that carries the connector directive and the position of that directive
/// among the connector directives on the field.
/// </summary>
internal sealed class ConnectorOriginMetadata
{
    public ConnectorOriginMetadata(
        string schemaName,
        string typeName,
        string fieldName,
        int index,
        string? label)
    {
        ArgumentException.ThrowIfNullOrEmpty(schemaName);
        ArgumentException.ThrowIfNullOrEmpty(typeName);
        ArgumentException.ThrowIfNullOrEmpty(fieldName);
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
    /// Gets the name of the type that declares the connected field.
    /// </summary>
    public string TypeName { get; }

    /// <summary>
    /// Gets the name of the connected field.
    /// </summary>
    public string FieldName { get; }

    /// <summary>
    /// Gets the zero-based position of the connector directive among the <c>@http</c> and
    /// <c>@map</c> directives on the field.
    /// </summary>
    public int Index { get; }

    /// <summary>
    /// Gets the id of the Apollo <c>@connect</c> directive, or <c>null</c> if it declares none.
    /// </summary>
    public string? Label { get; }
}
