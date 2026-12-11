namespace HotChocolate.Fusion.Connectors;

/// <summary>
/// Records the batch facts of a <c>@batch</c> lookup that the split rewrote into an internal
/// single-entity lookup in a generated source schema.
/// </summary>
internal sealed class ConnectorBatchMetadata
{
    public ConnectorBatchMetadata(string argumentName, int? maxSize, string keyFieldSelection)
    {
        ArgumentException.ThrowIfNullOrEmpty(argumentName);
        ArgumentException.ThrowIfNullOrEmpty(keyFieldSelection);

        ArgumentName = argumentName;
        MaxSize = maxSize;
        KeyFieldSelection = keyFieldSelection;
    }

    /// <summary>
    /// Gets the name of the list argument of the authored field that carries the keys.
    /// </summary>
    public string ArgumentName { get; }

    /// <summary>
    /// Gets the maximum number of keys per request, or <c>null</c> when the authored
    /// <c>@batch</c> sets none.
    /// </summary>
    public int? MaxSize { get; }

    /// <summary>
    /// Gets the field selection map that maps each element of the list argument to the key
    /// fields of the returned type.
    /// </summary>
    public string KeyFieldSelection { get; }
}
