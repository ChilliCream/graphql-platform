namespace Mocha;

/// <summary>
/// Marks the start of request handler execution and allows its changes to be undone without ending the transaction.
/// </summary>
internal interface IConsumerSavepoint
{
    ValueTask CreateAsync(CancellationToken cancellationToken);

    ValueTask RollbackAsync(CancellationToken cancellationToken);
}
