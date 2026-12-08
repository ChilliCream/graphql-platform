namespace HotChocolate.Fusion.Execution.Nodes;

internal sealed class SubscriptionResult
{
    private readonly IAsyncEnumerable<EventMessageResult>? _stream;

    private SubscriptionResult(
        ulong id,
        ExecutionStatus status,
        IAsyncEnumerable<EventMessageResult>? stream,
        IAsyncDisposable? subscription,
        IReadOnlyList<IError> errors)
    {
        Id = id;
        Status = status;
        _stream = stream;
        Subscription = subscription;
        Errors = errors;
    }

    internal static SubscriptionResult Success(
        ulong id,
        IAsyncEnumerable<EventMessageResult> stream,
        IAsyncDisposable? subscription)
        => new(id, ExecutionStatus.Success, stream, subscription, []);

    internal static SubscriptionResult Failed(
        ulong id,
        IReadOnlyList<IError> errors)
        => new(id, ExecutionStatus.Failed, stream: null, subscription: null, errors);

    public ulong Id { get; }

    public ExecutionStatus Status { get; }

    /// <summary>
    /// Gets the started subscription, which must be disposed whether or not its stream is read.
    /// It is <c>null</c> when the start failed and for event stream nodes.
    /// </summary>
    public IAsyncDisposable? Subscription { get; }

    /// <summary>
    /// Gets the errors that failed the start of the subscription, which are empty when it started.
    /// </summary>
    public IReadOnlyList<IError> Errors { get; }

    public IAsyncEnumerable<EventMessageResult> ReadStreamAsync()
    {
        if (_stream is null)
        {
            throw new InvalidOperationException();
        }

        return _stream;
    }
}
