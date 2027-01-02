namespace Mocha.Sagas;

/// <summary>
/// The in-memory saga store throws this when a saga state was changed, deleted or inserted since
/// the store loaded it. The PostgreSQL store throws the <c>DbUpdateConcurrencyException</c> of EF
/// Core instead, so a resilience policy for only that type does not match this exception, while a
/// policy for <see cref="Exception"/> or <c>Default()</c> does.
/// </summary>
public sealed class SagaConcurrencyException : Exception
{
    internal SagaConcurrencyException(string message) : base(message)
    {
    }
}
