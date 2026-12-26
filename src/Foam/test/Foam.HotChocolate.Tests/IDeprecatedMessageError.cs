using HotChocolate;

namespace Foam.HotChocolate.Tests;

/// <summary>
/// An own error interface whose message is deprecated.
/// </summary>
[GraphQLName("DeprecatedMessageError")]
public interface IDeprecatedMessageError
{
    [GraphQLDeprecated("old")]
    string Message { get; }
}
