namespace Mocha.Testing;

/// <summary>
/// A saga that moved to another state.
/// </summary>
/// <typeparam name="TState">The type that the list was read as.</typeparam>
/// <param name="From">
/// The state before the step, which is <c>__Initial</c> for a new saga instance.
/// </param>
/// <param name="To">The state after the step.</param>
/// <param name="State">A copy of the data of the saga as saved after the step.</param>
public sealed record Transitioned<TState>(string From, string To, TState State);
