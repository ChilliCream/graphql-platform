using HotChocolate.Language;

namespace HotChocolate.Types;

/// <summary>
/// A type system member that can be converted to an <see cref="ISyntaxNode"/>.
/// </summary>
public interface ISyntaxNodeProvider : ITypeSystemMember
{
    /// <summary>
    /// Creates an <see cref="ISyntaxNode"/> from a type system member.
    /// </summary>
    ISyntaxNode ToSyntaxNode();
}

/// <summary>
/// A type system member that can be converted to an <see cref="ISyntaxNode"/>.
/// </summary>
/// <typeparam name="TNode">The type of the syntax node.</typeparam>
public interface ISyntaxNodeProvider<out TNode> : ISyntaxNodeProvider
    where TNode : ISyntaxNode
{
    /// <summary>
    /// Creates an <see cref="ISyntaxNode"/> from a type system member.
    /// </summary>
    new TNode ToSyntaxNode();
}
