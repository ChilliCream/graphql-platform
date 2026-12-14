using HotChocolate.Language;
using HotChocolate.Utilities;

namespace HotChocolate.Types;

/// <summary>
/// <para>
/// The @deprecated directive is used within the type system definition
/// language to indicate deprecated portions of a GraphQL service’s schema,
/// such as deprecated fields on a type or deprecated enum values.
/// </para>
/// <para>
/// Deprecations include a reason for why it is deprecated,
/// which is formatted using Markdown syntax (as specified by CommonMark).
/// </para>
/// </summary>
[Serializable]
public sealed class DeprecatedDirective
{
    /// <summary>
    /// Initializes a new instance of <see cref="DeprecatedDirective"/>
    /// with the default reason, <c>No longer supported</c>.
    /// </summary>
    public DeprecatedDirective()
    {
        Reason = DirectiveNames.Deprecated.Arguments.DefaultReason;
    }

    /// <summary>
    /// Initializes a new instance of <see cref="DeprecatedDirective"/>
    /// </summary>
    /// <param name="reason">
    /// The deprecation reason.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="reason"/> is <c>null</c>.
    /// </exception>
    public DeprecatedDirective(string reason)
    {
        ArgumentNullException.ThrowIfNull(reason);

        Reason = reason;
    }

    /// <summary>
    /// Gets the deprecation reason.
    /// </summary>
    public string Reason { get; }

    /// <summary>
    /// Returns a deprecation directive syntax node representation.
    /// </summary>
    /// <returns>The directive syntax node representation.</returns>
    public DirectiveNode ToNode() => CreateNode(Reason);

    /// <summary>
    /// Returns a string that represents the current object.
    /// </summary>
    /// <returns>
    /// A string that represents the current object.
    /// </returns>
    public override string ToString() => ToNode().ToString();

    /// <summary>
    /// Creates a deprecation directive syntax node.
    /// </summary>
    /// <param name="reason">
    /// The deprecation reason.
    /// </param>
    /// <returns>
    /// Returns a new deprecation directive syntax node.
    /// </returns>
    public static DirectiveNode CreateNode(string? reason = null)
    {
        if (DirectiveNames.Deprecated.Arguments.DefaultReason.EqualsOrdinal(reason))
        {
            reason = null;
        }

        var arguments = reason is null
            ? Array.Empty<ArgumentNode>()
            : [new ArgumentNode(DirectiveNames.Deprecated.Arguments.Reason, reason)];

        return new DirectiveNode(
            null,
            new NameNode(DirectiveNames.Deprecated.Name),
            arguments);
    }
}
