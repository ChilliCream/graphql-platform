namespace Mocha;

/// <summary>
/// A point to which the consumer can roll back without ending its transaction.
/// </summary>
internal interface IConsumerSavepoint
{
    ValueTask CreateAsync(CancellationToken cancellationToken);

    ValueTask RollbackAsync(CancellationToken cancellationToken);
}
