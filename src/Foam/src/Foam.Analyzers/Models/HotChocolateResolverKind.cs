namespace Foam.Analyzers.Models;

/// <summary>
/// Tells how a method became a resolver of Hot Chocolate's source generator.
/// </summary>
internal enum HotChocolateResolverKind
{
    /// <summary>
    /// A member of a <c>[QueryType]</c> class.
    /// </summary>
    QueryType,

    /// <summary>
    /// A member of a <c>[MutationType]</c> class.
    /// </summary>
    MutationType,

    /// <summary>
    /// A member of an <c>[ObjectType&lt;T&gt;]</c> class.
    /// </summary>
    ObjectType,

    /// <summary>
    /// A static <c>[Query]</c> method.
    /// </summary>
    QueryMethod,

    /// <summary>
    /// A static <c>[Mutation]</c> method.
    /// </summary>
    MutationMethod
}
