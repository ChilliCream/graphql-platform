namespace Mocha.Testing;

/// <summary>
/// A message type that the harness handles in place of another service. Get it from
/// <see cref="MessageBusTestHarness.On{TMessage}"/> and say with a method of
/// <see cref="OnExtensions"/> what the harness does with a message.
/// </summary>
/// <typeparam name="TMessage">The message type that the harness handles.</typeparam>
public sealed class On<TMessage> : IOn<TMessage, TMessage>
{
    internal On(MessageBusTestHarness harness)
    {
        Harness = harness;
    }

    internal MessageBusTestHarness Harness { get; }
}
