using Mocha.Sagas;

namespace Mocha.Testing;

/// <summary>
/// A sequence of messages and expectations for a single saga instance.
/// </summary>
public sealed class SagaTestPlan<TState> where TState : SagaStateBase
{
    private readonly SagaTester<TState> _tester;
    private readonly List<Func<CancellationToken, Task>> _steps = [];
    private RecordedMessage? _lastMessage;

    internal SagaTestPlan(SagaTester<TState> tester) => _tester = tester;

    /// <summary>Starts with an existing state before the first event.</summary>
    public SagaTestPlan<TState> WithState(TState state)
        => Check(() => _tester.SetState(state));

    /// <summary>Supplies reply and correlation metadata on the active state.</summary>
    public SagaTestPlan<TState> WithMetadata(Uri replyAddress, string correlationId)
    {
        ArgumentNullException.ThrowIfNull(replyAddress);
        ArgumentException.ThrowIfNullOrEmpty(correlationId);
        return Check(() => _tester.SetMetadata(replyAddress, correlationId));
    }

    /// <summary>Sets the test reply address and a stable correlation identifier.</summary>
    public SagaTestPlan<TState> WithDefaultMetadata()
        => WithMetadata(SagaTester.ReplyAddress, "7a921d31-b758-4cc8-b849-296669b97e41");

    /// <summary>Delivers a message correlated to the active instance, if any.</summary>
    public SagaTestPlan<TState> On(object message)
    {
        ArgumentNullException.ThrowIfNull(message);
        _steps.Add(ct =>
        {
            _lastMessage = null;
            return _tester.ExecuteAsync(message, ct);
        });
        return this;
    }

    /// <summary>Checks the state name, including the final state after completion.</summary>
    public SagaTestPlan<TState> ExpectState(string expected)
        => Check(() => _tester.ExpectState(expected));

    /// <summary>Checks that the saga has completed and removed its stored state.</summary>
    public SagaTestPlan<TState> ExpectCompletion() => Check(_tester.ExpectCompleted);

    /// <summary>Checks exactly one send of the specified type in the current step.</summary>
    public SagaTestPlan<TState> ExpectSendMessage<TMessage>(
        Action<TState, TMessage>? assert = null)
        => ExpectMessage(MessageOperation.Send, assert);

    /// <summary>Awaits the assertion on the single matching send message.</summary>
    public SagaTestPlan<TState> ExpectSendMessage<TMessage>(
        Func<TState, TMessage, Task> assert)
        => ExpectMessage(MessageOperation.Send, assert);

    /// <summary>Checks exactly one publication of the specified type in the current step.</summary>
    public SagaTestPlan<TState> ExpectPublishedMessage<TMessage>(
        Action<TState, TMessage>? assert = null)
        => ExpectMessage(MessageOperation.Publish, assert);

    /// <summary>Awaits the assertion on the single matching published message.</summary>
    public SagaTestPlan<TState> ExpectPublishedMessage<TMessage>(
        Func<TState, TMessage, Task> assert)
        => ExpectMessage(MessageOperation.Publish, assert);

    /// <summary>Checks exactly one reply of the specified type in the current step.</summary>
    public SagaTestPlan<TState> ExpectReplyMessage<TMessage>(
        Action<TState, TMessage>? assert = null)
        => ExpectMessage(MessageOperation.Reply, assert);

    /// <summary>Awaits the assertion on the single matching reply message.</summary>
    public SagaTestPlan<TState> ExpectReplyMessage<TMessage>(
        Func<TState, TMessage, Task> assert)
        => ExpectMessage(MessageOperation.Reply, assert);

    /// <summary>Checks the options of the most recently matched send in the current step.</summary>
    public SagaTestPlan<TState> ExpectSendOptions(Action<SendOptions> assert)
    {
        ArgumentNullException.ThrowIfNull(assert);
        return Check(() => assert(_lastMessage?.Options is SendOptions options
            ? options
            : throw ThrowHelper.ExpectedSend()));
    }

    /// <summary>Awaits the assertion on the most recently matched send options.</summary>
    public SagaTestPlan<TState> ExpectSendOptions(Func<SendOptions, Task> assert)
    {
        ArgumentNullException.ThrowIfNull(assert);
        _steps.Add(_ => assert(_lastMessage?.Options is SendOptions options
            ? options
            : throw ThrowHelper.ExpectedSend()));
        return this;
    }

    /// <summary>
    /// Runs the steps once in order and disposes the tester, including when a step fails.
    /// </summary>
    public async Task RunAll(CancellationToken cancellationToken = default)
    {
        await using var lifetime = _tester.ConfigureAwait(false);
        foreach (var step in _steps)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await step(cancellationToken).ConfigureAwait(false);
        }
    }

    private TState GetState() => _tester.State ?? throw ThrowHelper.NoState();

    private SagaTestPlan<TState> ExpectMessage<TMessage>(
        MessageOperation operation,
        Action<TState, TMessage>? assert)
        => Check(() =>
        {
            _lastMessage = _tester.Single<TMessage>(operation);
            assert?.Invoke(GetState(), (TMessage)_lastMessage.Message);
        });

    private SagaTestPlan<TState> ExpectMessage<TMessage>(
        MessageOperation operation,
        Func<TState, TMessage, Task> assert)
    {
        ArgumentNullException.ThrowIfNull(assert);
        _steps.Add(_ =>
        {
            _lastMessage = _tester.Single<TMessage>(operation);
            return assert(GetState(), (TMessage)_lastMessage.Message);
        });
        return this;
    }

    private SagaTestPlan<TState> Check(Action check)
    {
        _steps.Add(_ =>
        {
            check();
            return Task.CompletedTask;
        });
        return this;
    }
}
