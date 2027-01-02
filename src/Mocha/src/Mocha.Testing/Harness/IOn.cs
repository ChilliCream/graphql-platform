namespace Mocha.Testing;

/// <summary>
/// An <see cref="On{TMessage}"/> seen as a more general type of its message, so that the methods
/// of <see cref="OnExtensions"/> can infer the response type of a request.
/// </summary>
/// <typeparam name="TMessage">The message type that the harness handles.</typeparam>
/// <typeparam name="TMessageAs">A type that the message is assignable to.</typeparam>
public interface IOn<TMessage, out TMessageAs>;
