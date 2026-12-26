using HotChocolate;

namespace Foam.HotChocolate.Tests;

/// <summary>
/// An own error interface whose message can be null.
/// </summary>
[GraphQLName("OptionalMessageError")]
public interface IOptionalMessageError
{
    string? Message { get; }
}
