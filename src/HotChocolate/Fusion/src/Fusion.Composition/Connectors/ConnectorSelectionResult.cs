using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;

namespace HotChocolate.Fusion.Connectors;

/// <summary>
/// The result of reading the selection of a connector.
/// </summary>
internal sealed class ConnectorSelectionResult
{
    internal ConnectorSelectionResult(
        ImmutableArray<ConnectorProvidedField> fields,
        ConnectorSelectionError? error)
    {
        Fields = fields;
        Error = error;
    }

    /// <summary>
    /// Gets the provided fields in the order they are found, parents before the fields selected
    /// under them. The collection is empty when the selection cannot be parsed.
    /// </summary>
    public ImmutableArray<ConnectorProvidedField> Fields { get; }

    /// <summary>
    /// Gets the parser error, or <c>null</c> when the selection was parsed.
    /// </summary>
    public ConnectorSelectionError? Error { get; }

    /// <summary>
    /// Gets a value indicating whether the selection was parsed.
    /// </summary>
    [MemberNotNullWhen(false, nameof(Error))]
    public bool IsParsed => Error is null;
}
