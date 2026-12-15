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
    /// The label of the generated source schema, if declared.
    /// </summary>
    public string? Label { get; init; }
}
