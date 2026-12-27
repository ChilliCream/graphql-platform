namespace HotChocolate.Fusion.Types.Metadata;

public sealed record SourceSchemaInfo(
    string Key,
    string Name,
    string? ConnectorKind)
{
    public SourceSchemaInfo(
        string key,
        string name,
        string? connectorKind,
        bool allowNonResolvableInterfaceObjects)
        : this(key, name, connectorKind)
    {
        AllowNonResolvableInterfaceObjects = allowNonResolvableInterfaceObjects;
    }

    public bool AllowNonResolvableInterfaceObjects { get; init; }

    /// <summary>
    /// The authored source schema name, if declared.
    /// </summary>
    public string? Origin { get; init; }

    /// <summary>
    /// The coordinate of the connector, in the form <c>Type.field#index</c>, or <c>Type#index</c>
    /// for a connector on a type. The index is the position among the connectors of the field or
    /// the type. <c>null</c> if the source schema is not generated from a connector.
    /// </summary>
    public string? Coordinate { get; init; }

    /// <summary>
    /// The id of the Apollo <c>@connect</c> directive the source schema is generated from.
    /// <c>null</c> if the connector declares no id.
    /// </summary>
    public string? Label { get; init; }
}
