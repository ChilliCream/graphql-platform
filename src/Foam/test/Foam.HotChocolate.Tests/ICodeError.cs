using HotChocolate;

namespace Foam.HotChocolate.Tests;

/// <summary>
/// An own error interface that has a code instead of a message.
/// </summary>
[GraphQLName("CodeError")]
public interface ICodeError
{
    string Code { get; }
}
