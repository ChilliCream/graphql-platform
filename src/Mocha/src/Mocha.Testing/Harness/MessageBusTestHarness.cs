using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Sagas;

namespace Mocha.Testing;

/// <summary>
/// The test harness of one host. Add it with
/// <see cref="MessageBusTestHarnessServiceCollectionExtensions.AddMessageBusTestHarness"/> and
/// get it from the container of the host.
/// </summary>
/// <remarks>
/// After a <see cref="ResetAsync"/> that did not finish, every method except
/// <see cref="ToString"/> throws <see cref="MessageBusTestHarnessException"/>. After a failed
/// <see cref="RedeliverAsync{T}"/>, <see cref="Verify"/> and the lists throw it until
/// <see cref="WaitUntilIdleAsync(CancellationToken)"/> has thrown it or
/// <see cref="ResetAsync"/> was called.
/// </remarks>
public sealed class MessageBusTestHarness
{
    // Nothing that waits for a timer continues inside a clock that moves on this scheduler.
    private static readonly TaskScheduler s_clockScheduler =
        new ConcurrentExclusiveSchedulerPair().ConcurrentScheduler;

    private readonly IServiceProvider _services;
    private readonly HarnessRecorder _recorder;
    private readonly PlayedConsumers _played = new();
    private volatile bool _isUnusable;

    // The runtime is built on first use, so it is not resolved here.
    internal MessageBusTestHarness(IServiceProvider services, HarnessRecorder recorder)
    {
        _services = services;
        _recorder = recorder;
    }

    /// <summary>
    /// Starts the message bus and its messaging workers, for a bare service container only. A real
    /// host starts the bus itself. Disposing the container stops what this call started.
    /// </summary>
    /// <param name="cancellationToken">Cancels the start.</param>
    /// <exception cref="InvalidOperationException">The message bus is already running.</exception>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        ThrowIfUnusable("harness.StartAsync");

        var runtime = _services.GetRequiredService<IMessagingRuntime>();
        if (runtime is MessagingRuntime { IsStarted: true })
        {
            throw ThrowHelper.MessageBusAlreadyRunning();
        }

        var workers = _services.GetMessagingHostedServices().ToArray();

        // Resolved after the workers, so the container disposes it first and it can stop them.
        var lifetime = _services.GetRequiredService<HarnessBusLifetime>();
        await lifetime.StartAsync(workers, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Names a message type that the harness handles for the rest of the test, in place of the
    /// other service. The method of <see cref="OnExtensions"/> that follows says what the harness
    /// does with a message.
    /// </summary>
    /// <remarks>
    /// The harness handles a request type or a sent message type alone, and is one more subscriber
    /// of a published one. What it handles is in no list of attempts or dead letters.
    /// </remarks>
    /// <typeparam name="TMessage">The message type that the harness handles.</typeparam>
    /// <exception cref="MessageBusTestHarnessException">
    /// The bus is not running, the host handles the message type itself, or the transport of the
    /// type cannot add a receive endpoint to a running bus.
    /// </exception>
    public On<TMessage> On<TMessage>()
    {
        ThrowIfUnusable($"harness.On<{MessageTypeName.Format(typeof(TMessage))}>()");

        var runtime = _services.GetRequiredService<IMessagingRuntime>();
        PlayedConsumers.ThrowIfCannotPlay(runtime, typeof(TMessage));

        return new On<TMessage>(this);
    }

    /// <summary>
    /// Waits until the host has no messaging work left: nothing queued, running, due, or committed
    /// to the outbox and unsent. A message scheduled for later and a wait on a test clock, such as
    /// a retry delay, do not count.
    /// </summary>
    /// <remarks>
    /// Work that a handler starts outside messaging and does not await is not seen. Only the token
    /// ends the wait for a host that stays busy, such as one whose queued message cannot be read
    /// because waiting messages fill every place of its endpoint. A test of that case needs more
    /// places or moves the clock itself. An outbox row that waits for the ordering key of a row
    /// whose relay waits keeps the host busy too, until the test moves the clock itself.
    /// </remarks>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <exception cref="MessageBusTestHarnessException">
    /// A transport does not report its queue deliveries, a request was sent that nothing in the
    /// host can answer, the outcome of an outbox transaction is unknown, or an exception left the
    /// receive pipeline of a <see cref="RedeliverAsync{T}"/>.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// The token was cancelled while the host was busy. The message lists the pending work.
    /// </exception>
    public async Task WaitUntilIdleAsync(CancellationToken cancellationToken)
    {
        ThrowIfUnusable("harness.WaitUntilIdleAsync");
        ThrowIfQueueDeliveriesAreNotReported("harness.WaitUntilIdleAsync");

        await _recorder.WaitUntilIdleAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Waits until all hosts are idle at the same moment, each as
    /// <see cref="WaitUntilIdleAsync(CancellationToken)"/> judges it, and no message travels
    /// between them. A message in a queue that any of the hosts consumes counts.
    /// </summary>
    /// <remarks>
    /// The hosts must use the same clock, because the clock of the host that sent a message says
    /// whether it is due, and must name their database server the same way. No call advances or
    /// resets several hosts. All hosts that are waited for together have to be reset after a test.
    /// </remarks>
    /// <param name="harnesses">
    /// The harnesses of the hosts. A harness that is given twice counts once.
    /// </param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <exception cref="ArgumentException">No harness is given.</exception>
    /// <exception cref="MessageBusTestHarnessException">
    /// For one of the reasons of <see cref="WaitUntilIdleAsync(CancellationToken)"/>, in any of
    /// the hosts.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// The token was cancelled while a host was busy. The message lists the pending work of all
    /// hosts.
    /// </exception>
    public static async Task WaitUntilIdleAsync(
        IEnumerable<MessageBusTestHarness> harnesses,
        CancellationToken cancellationToken)
    {
        const string call = "harness.WaitUntilIdleAsync";
        ArgumentNullException.ThrowIfNull(harnesses);

        var hosts = harnesses.Distinct().ToArray();
        if (hosts.Length == 0)
        {
            throw ThrowHelper.NoHarnesses(nameof(harnesses));
        }

        foreach (var harness in hosts)
        {
            ArgumentNullException.ThrowIfNull(harness, nameof(harnesses));
            harness.ThrowIfUnusable(call);
            harness.ThrowIfQueueDeliveriesAreNotReported(call);
        }

        await HarnessRecorder
            .WaitUntilIdleAsync(
                Array.ConvertAll(hosts, h => h._recorder),
                Array.ConvertAll(
                    hosts,
                    h => HarnessRecorder.NameOf(
                        h._services.GetRequiredService<IMessagingRuntime>().Host)),
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Moves the clock of the host by the amount and runs what comes due on the way, in order and
    /// each at its own due time. It returns when the host is idle.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The clock is the <see cref="TimeProvider"/> of the host, which must be a
    /// <see cref="FakeTimeProvider"/>. Moving that clock directly also runs due work, but does not
    /// stop at the due times in between.
    /// </para>
    /// <para>
    /// The advance calls wait for this host only. On a clock that several hosts share, they also
    /// move the clock of the others, without stopping at their due times.
    /// </para>
    /// <para>
    /// A message that was committed to the outbox on the <c>DbTransaction</c> of the application
    /// is sent once the clock has moved by the polling interval of the outbox.
    /// </para>
    /// </remarks>
    /// <param name="amount">
    /// How far the clock moves. Zero only waits for the host to be idle.
    /// </param>
    /// <param name="cancellationToken">Cancels the waits. The clock stays where it is then.</param>
    /// <exception cref="ArgumentOutOfRangeException">The amount is below zero.</exception>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host uses another clock, or for one of the reasons of
    /// <see cref="WaitUntilIdleAsync(CancellationToken)"/>.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// The token was cancelled before the call ended.
    /// </exception>
    public async Task AdvanceAsync(TimeSpan amount, CancellationToken cancellationToken)
    {
        const string call = "harness.AdvanceAsync";
        var clock = TestClockFor(call);
        ArgumentOutOfRangeException.ThrowIfLessThan(amount, TimeSpan.Zero);

        await StepToAsync(clock, () => clock.GetUtcNow() + amount, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Moves the clock of the host to the next immediate retry of a message of the type, as
    /// <see cref="AdvanceAsync"/> does, after the host is idle.
    /// </summary>
    /// <typeparam name="T">A type that the message of the retry is assignable to.</typeparam>
    /// <param name="cancellationToken">Cancels the waits. The clock stays where it is then.</param>
    /// <exception cref="MessageBusTestHarnessException">
    /// No such retry is parked, the host uses another clock than a
    /// <see cref="FakeTimeProvider"/>, or for one of the reasons of
    /// <see cref="WaitUntilIdleAsync(CancellationToken)"/>.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// The token was cancelled before the call ended.
    /// </exception>
    public Task AdvanceToNextRetryAsync<T>(CancellationToken cancellationToken)
        => AdvanceToNextAsync<T>(
            ParkedDeliveryKind.Retry,
            "harness.AdvanceToNextRetryAsync",
            "retry",
            cancellationToken);

    /// <summary>
    /// Moves the clock of the host to the next delayed redelivery of a message of the type, as
    /// <see cref="AdvanceAsync"/> does, after the host is idle.
    /// </summary>
    /// <typeparam name="T">A type that the redelivered message is assignable to.</typeparam>
    /// <param name="cancellationToken">Cancels the waits. The clock stays where it is then.</param>
    /// <exception cref="MessageBusTestHarnessException">
    /// No such redelivery is parked, the host uses another clock than a
    /// <see cref="FakeTimeProvider"/>, or for one of the reasons of
    /// <see cref="WaitUntilIdleAsync(CancellationToken)"/>.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// The token was cancelled before the call ended.
    /// </exception>
    public Task AdvanceToNextRedeliveryAsync<T>(CancellationToken cancellationToken)
        => AdvanceToNextAsync<T>(
            ParkedDeliveryKind.Redelivery,
            "harness.AdvanceToNextRedeliveryAsync",
            "redelivery",
            cancellationToken);

    /// <summary>
    /// The check at the end of a test: throws while the host still has messaging work, when a
    /// handler failed or no handler matched a message and the test did not read it, when a
    /// message was lost without a failed handler, or when a redelivery failed. It does not wait
    /// and changes nothing.
    /// </summary>
    /// <remarks>
    /// A failed attempt is read once <see cref="Failed{T}"/> or <see cref="DeadLettered{T}"/> was
    /// called after it, for every message type or for one that its message is assignable to.
    /// A message is lost without a failed handler when it was moved to an error queue, or dropped
    /// with an exception, and the last attempt of no handler for that delivery failed.
    /// Its <see cref="DeadLettered{T}"/> entry is read by the same rule. A lost message without
    /// such an entry cannot be read.
    /// A skipped message is read once <see cref="Skipped{T}"/> was called after it, by the same
    /// rule as a failed attempt. A read of skipped messages reads no failure, and a read of
    /// failures no skipped message.
    /// <see cref="MessageBusTestHarnessOptions.AllowUnreadFailures"/> turns off the checks of
    /// failures, lost messages and skipped messages only.
    /// </remarks>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, a failure or a skipped message was not read, a message was lost without
    /// a failed handler, a redelivery failed, the outcome of an outbox transaction is unknown, or
    /// a transport does not report its queue deliveries.
    /// </exception>
    public void Verify()
    {
        ThrowIfUnusable("harness.Verify");
        ThrowIfQueueDeliveriesAreNotReported("harness.Verify");

        var options = _services.GetRequiredService<MessageBusTestHarnessOptions>();
        _recorder.Verify(options.UnreadFailuresAllowed);
    }

    /// <summary>
    /// Delivers the message of a consumed entry once more, to the handler of that entry only, as
    /// a broker does that delivers a message twice. It returns when the delivery has started, so
    /// await <see cref="WaitUntilIdleAsync(CancellationToken)"/> for its end.
    /// </summary>
    /// <remarks>
    /// The delivery adds an entry to <see cref="Consumed{T}"/> or <see cref="Failed{T}"/> with
    /// the same message id, unless an inbox finds the duplicate and the handler does not run.
    /// </remarks>
    /// <typeparam name="T">The type that the list of the entry was read as.</typeparam>
    /// <param name="delivery">An entry that this harness returned.</param>
    /// <param name="cancellationToken">
    /// Cancels the start. A handler that runs is cancelled by <see cref="ResetAsync"/>.
    /// </param>
    /// <exception cref="MessageBusTestHarnessException">
    /// This harness did not record the entry, or the transport cannot deliver a message to one
    /// handler again. An exception that leaves the receive pipeline is the inner exception of
    /// what the next <see cref="WaitUntilIdleAsync(CancellationToken)"/> throws.
    /// </exception>
    public Task RedeliverAsync<T>(Consumed<T> delivery, CancellationToken cancellationToken)
    {
        ThrowIfUnusable("harness.RedeliverAsync");
        ArgumentNullException.ThrowIfNull(delivery);

        if (delivery.Recorded.Recorder != _recorder)
        {
            throw ThrowHelper.RedeliveryNotRecorded(MessageTypeName.Format(typeof(T)));
        }

        var attempt = delivery.Recorded.Attempt;
        var endpoint = attempt.Event.Endpoint!;
        var consumer = attempt.Event.Consumer!;

        if (!endpoint.SupportsRedelivery)
        {
            throw ThrowHelper.RedeliveryNotSupported(endpoint.Transport.Name);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellationToken);
        }

        // Completed asynchronously, so that the caller does not continue inside the pipeline.
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var redelivery = new HarnessEvent
        {
            Stage = HarnessStage.Delivery,
            MessageId = attempt.Envelope!.MessageId,
            Envelope = attempt.Envelope,
            Source = endpoint.Source.Address?.ToString(),
            DeliveryId = Guid.NewGuid().ToString("D"),
            Consumer = consumer,
            Started = started
        };
        var generation = _recorder.StartRedelivery(redelivery);

        // The handler must not run on the thread of the caller, which it could block.
        _ = Task.Run(
            () => RunRedeliveryAsync(endpoint, redelivery, generation),
            CancellationToken.None);

        return started.Task;
    }

    /// <summary>
    /// Cleans the host for the next test: cancels the running handlers, waits until they have
    /// ended, removes the waiting messages and the answers of <see cref="On{TMessage}"/>, and
    /// forgets everything recorded. It checks nothing, so call <see cref="Verify"/> before it.
    /// </summary>
    /// <remarks>
    /// The bus keeps running, and saga state, inbox records and business data stay. Await your own
    /// bus calls first, because a message that code outside a handler publishes during the reset
    /// can survive it. An open circuit breaker survives a reset. When the reset fails for another
    /// reason than the ones below, its exception is thrown and the harness cannot be used any more.
    /// </remarks>
    /// <param name="cancellationToken">
    /// Stops waiting for work that does not end. The harness cannot be used any more then.
    /// </param>
    /// <exception cref="MessageBusTestHarnessException">
    /// The token was cancelled before the reset finished, or a transport cannot empty its queues.
    /// Nothing was changed in the latter case.
    /// </exception>
    public async Task ResetAsync(CancellationToken cancellationToken)
    {
        ThrowIfUnusable("harness.ResetAsync");

        var runtime = _services.GetRequiredService<IMessagingRuntime>();
        ThrowIfQueuesCannotBeEmptied(runtime);

        // The reset cancels the running redeliveries, which is no failure.
        _recorder.DiscardRedeliveries();

        try
        {
            await runtime.ClearMessagesAsync(cancellationToken).ConfigureAwait(false);

            // After the running work has stopped, so that no handler holds a removed message.
            await _played.RemoveAllAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _isUnusable = true;
            throw ThrowHelper.ResetCancelled(_recorder.RenderPending());
        }
        catch
        {
            _isUnusable = true;
            throw;
        }

        // After the messages, because a cancelled handler still reports its end.
        _recorder.Clear();
    }

    /// <summary>
    /// Everything the harness recorded: each message with how it left and its JSON content, the
    /// attempts of its handlers with the saga steps they took, and below them what those handlers
    /// sent. It holds no times, durations, stack traces or ids of the bus, and the same scenario
    /// gives the same text.
    /// </summary>
    /// <remarks>
    /// It does not wait and reads no failure. While the host is busy, it shows what was recorded
    /// so far. A chain of messages is shown 50 deep, and what follows it starts a new tree.
    /// </remarks>
    public override string ToString() => _recorder.Render();

    /// <summary>
    /// The messages that the application published and that left the host.
    /// </summary>
    /// <typeparam name="T">A type that the messages are assignable to.</typeparam>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, the outcome of an outbox transaction is unknown, or a transport does not
    /// report its queue deliveries.
    /// </exception>
    public IReadOnlyList<Published<T>> Published<T>()
        => ReadPublished<T>($"harness.Published<{MessageTypeName.Format(typeof(T))}>");

    /// <summary>
    /// The messages that the application sent and that left the host. A request that was sent with
    /// a reply address is in <see cref="Requested{T}"/> instead.
    /// </summary>
    /// <typeparam name="T">A type that the messages are assignable to.</typeparam>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, the outcome of an outbox transaction is unknown, or a transport does not
    /// report its queue deliveries.
    /// </exception>
    public IReadOnlyList<Sent<T>> Sent<T>()
        => ReadSent<T>($"harness.Sent<{MessageTypeName.Format(typeof(T))}>");

    /// <summary>
    /// The requests that the application sent and that left the host.
    /// </summary>
    /// <typeparam name="T">A type that the requests are assignable to.</typeparam>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, the outcome of an outbox transaction is unknown, or a transport does not
    /// report its queue deliveries.
    /// </exception>
    public IReadOnlyList<Requested<T>> Requested<T>()
        => ReadRequested<T>($"harness.Requested<{MessageTypeName.Format(typeof(T))}>");

    /// <summary>
    /// The messages that the application scheduled. They are in no other outgoing list, and they
    /// stay after their delivery.
    /// </summary>
    /// <typeparam name="T">A type that the messages are assignable to.</typeparam>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, the outcome of an outbox transaction is unknown, or a transport does not
    /// report its queue deliveries.
    /// </exception>
    public IReadOnlyList<Scheduled<T>> Scheduled<T>()
        => ReadScheduled<T>($"harness.Scheduled<{MessageTypeName.Format(typeof(T))}>");

    /// <summary>
    /// The replies that the application gave to requests and that left the host, by the type of the
    /// reply. The acknowledgements of the bus are not among them.
    /// </summary>
    /// <typeparam name="T">A type that the replies are assignable to.</typeparam>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, the outcome of an outbox transaction is unknown, or a transport does not
    /// report its queue deliveries.
    /// </exception>
    public IReadOnlyList<Replied<T>> Replied<T>()
        => ReadReplied<T>($"harness.Replied<{MessageTypeName.Format(typeof(T))}>");

    /// <summary>
    /// The attempts that succeeded as a whole, including the middleware around the handler.
    /// </summary>
    /// <typeparam name="T">A type that the messages are assignable to.</typeparam>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, the outcome of an outbox transaction is unknown, or a transport does not
    /// report its queue deliveries.
    /// </exception>
    public IReadOnlyList<Consumed<T>> Consumed<T>()
        => ReadConsumed<T>($"harness.Consumed<{MessageTypeName.Format(typeof(T))}>");

    /// <summary>
    /// The attempts that failed, or whose failure a middleware swallowed. A message that cannot
    /// be deserialized is only in <see cref="Failed()"/>.
    /// </summary>
    /// <typeparam name="T">A type that the messages are assignable to.</typeparam>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, the outcome of an outbox transaction is unknown, or a transport does not
    /// report its queue deliveries.
    /// </exception>
    public IReadOnlyList<Failed<T>> Failed<T>()
        => ReadFailed<T>(
            $"harness.Failed<{MessageTypeName.Format(typeof(T))}>",
            static message => message is T,
            static ended => ended.Message);

    /// <summary>
    /// The messages that the bus gave up on and moved to an error queue. A request that fails is
    /// answered instead and is not among them.
    /// </summary>
    /// <typeparam name="T">A type that the messages are assignable to.</typeparam>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, the outcome of an outbox transaction is unknown, or a transport does not
    /// report its queue deliveries.
    /// </exception>
    public IReadOnlyList<DeadLettered<T>> DeadLettered<T>()
        => ReadDeadLettered<T>(
            $"harness.DeadLettered<{MessageTypeName.Format(typeof(T))}>",
            static message => message is T);

    /// <summary>
    /// The messages that reached the host and matched no handler, one entry for each delivery. A
    /// message that cannot be deserialized is only in <see cref="Skipped()"/>.
    /// </summary>
    /// <typeparam name="T">A type that the messages are assignable to.</typeparam>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, the outcome of an outbox transaction is unknown, or a transport does not
    /// report its queue deliveries.
    /// </exception>
    public IReadOnlyList<Skipped<T>> Skipped<T>()
        => ReadSkipped<T>(
            $"harness.Skipped<{MessageTypeName.Format(typeof(T))}>",
            static message => message is T,
            static skipped => skipped.Message);

    /// <summary>
    /// The times a saga moved to another state. A step that stays in its state has no entry, and
    /// neither has one that was rolled back with its failed attempt.
    /// </summary>
    /// <typeparam name="TState">A type that the saga states are assignable to.</typeparam>
    /// <returns>A new list, in the order things happened.</returns>
    /// <remarks>
    /// A step stays listed when a middleware swallows the failure of its attempt, even if a
    /// transaction outside the saga store then rolled the step back.
    /// </remarks>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, the outcome of an outbox transaction is unknown, or a transport does not
    /// report its queue deliveries.
    /// </exception>
    public IReadOnlyList<Transitioned<TState>> Transitioned<TState>()
        where TState : SagaStateBase
    {
        var call = $"harness.Transitioned<{MessageTypeName.Format(typeof(TState))}>";
        ThrowIfUnusable($"{call}()");
        ThrowIfQueueDeliveriesAreNotReported(call);

        var entries = new List<Transitioned<TState>>();
        foreach (var transition in _recorder.Transitions(call))
        {
            if (transition.State is TState state)
            {
                entries.Add(new(transition.From, transition.To, state));
            }
        }

        return [.. entries];
    }

    /// <summary>
    /// The entries of <see cref="Published{T}"/> for every message type.
    /// </summary>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, the outcome of an outbox transaction is unknown, or a transport does not
    /// report its queue deliveries.
    /// </exception>
    public IReadOnlyList<Published<object>> Published()
        => ReadPublished<object>("harness.Published");

    /// <summary>
    /// The entries of <see cref="Sent{T}"/> for every message type.
    /// </summary>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, the outcome of an outbox transaction is unknown, or a transport does not
    /// report its queue deliveries.
    /// </exception>
    public IReadOnlyList<Sent<object>> Sent()
        => ReadSent<object>("harness.Sent");

    /// <summary>
    /// The entries of <see cref="Requested{T}"/> for every message type.
    /// </summary>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, the outcome of an outbox transaction is unknown, or a transport does not
    /// report its queue deliveries.
    /// </exception>
    public IReadOnlyList<Requested<object>> Requested()
        => ReadRequested<object>("harness.Requested");

    /// <summary>
    /// The entries of <see cref="Scheduled{T}"/> for every message type.
    /// </summary>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, the outcome of an outbox transaction is unknown, or a transport does not
    /// report its queue deliveries.
    /// </exception>
    public IReadOnlyList<Scheduled<object>> Scheduled()
        => ReadScheduled<object>("harness.Scheduled");

    /// <summary>
    /// The entries of <see cref="Replied{T}"/> for every message type.
    /// </summary>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, the outcome of an outbox transaction is unknown, or a transport does not
    /// report its queue deliveries.
    /// </exception>
    public IReadOnlyList<Replied<object>> Replied()
        => ReadReplied<object>("harness.Replied");

    /// <summary>
    /// The entries of <see cref="Consumed{T}"/> for every message type.
    /// </summary>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, the outcome of an outbox transaction is unknown, or a transport does not
    /// report its queue deliveries.
    /// </exception>
    public IReadOnlyList<Consumed<object>> Consumed()
        => ReadConsumed<object>("harness.Consumed");

    /// <summary>
    /// The entries of <see cref="Failed{T}"/> for every message type, and those of messages that
    /// cannot be deserialized, which have their envelope as the message.
    /// </summary>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, the outcome of an outbox transaction is unknown, or a transport does not
    /// report its queue deliveries.
    /// </exception>
    public IReadOnlyList<Failed<object>> Failed()
        => ReadFailed<object>(
            "harness.Failed",
            static _ => true,
            static ended => ended.Message ?? ended.Envelope);

    /// <summary>
    /// The entries of <see cref="DeadLettered{T}"/> for every message type.
    /// </summary>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, the outcome of an outbox transaction is unknown, or a transport does not
    /// report its queue deliveries.
    /// </exception>
    public IReadOnlyList<DeadLettered<object>> DeadLettered()
        => ReadDeadLettered<object>("harness.DeadLettered", static _ => true);

    /// <summary>
    /// The entries of <see cref="Skipped{T}"/> for every message type, and those of messages that
    /// cannot be deserialized, which have their envelope as the message.
    /// </summary>
    /// <returns>A new list, in the order things happened.</returns>
    /// <exception cref="MessageBusTestHarnessException">
    /// The host is busy, the outcome of an outbox transaction is unknown, or a transport does not
    /// report its queue deliveries.
    /// </exception>
    public IReadOnlyList<Skipped<object>> Skipped()
        => ReadSkipped<object>(
            "harness.Skipped",
            static _ => true,
            static skipped => skipped.Message ?? skipped.Envelope);

    /// <summary>
    /// Handles the message type with the answer, from the messages that arrive after this call.
    /// The first call for a type blocks until the harness receives its messages.
    /// </summary>
    internal void Play(Type messageType, Func<IConsumeContext, ValueTask> answer)
    {
        ThrowIfUnusable($"harness.On<{MessageTypeName.Format(messageType)}>()");

        var runtime = _services.GetRequiredService<IMessagingRuntime>();

        // On a thread of the pool, so that nothing returns to the context of the caller, which
        // is blocked here.
        Task.Run(() => _played.PlayAsync(runtime, messageType, answer)).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Takes the requests of the type and never answers them. A handler of the host that waits for
    /// one is parked until the request is due.
    /// </summary>
    internal void PlayWithoutReply(Type requestType)
    {
        var timeout = _services
            .GetRequiredService<IMessagingRuntime>()
            .Services
            .GetRequiredService<DeferredResponseManager>()
            .DefaultTimeout;

        Play(
            requestType,
            context =>
            {
                // A request has a message id and a send time once it was received.
                _recorder.LeaveUnanswered(context.MessageId!, context.SentAt!.Value + timeout);
                return ValueTask.CompletedTask;
            });
    }

    /// <summary>
    /// Refuses a call after a reset that left the host unclean.
    /// </summary>
    internal void ThrowIfUnusable(string call)
    {
        if (_isUnusable)
        {
            throw ThrowHelper.Unusable(call);
        }
    }

    /// <summary>
    /// Refuses a call that needs to see every queue delivery, on a transport that does not report
    /// them.
    /// </summary>
    internal void ThrowIfQueueDeliveriesAreNotReported(string call)
    {
        foreach (var transport in _services.GetRequiredService<IMessagingRuntime>().Transports)
        {
            if (!transport.ReportsQueueDeliveries)
            {
                throw ThrowHelper.QueueDeliveriesNotReported(call, transport.Name);
            }
        }
    }

    private FakeTimeProvider TestClockFor(string call)
    {
        ThrowIfUnusable($"{call}()");
        ThrowIfQueueDeliveriesAreNotReported(call);

        return _services.GetService<TimeProvider>() as FakeTimeProvider
            ?? throw ThrowHelper.TestClockRequired(call);
    }

    private async Task AdvanceToNextAsync<T>(
        ParkedDeliveryKind kind,
        string method,
        string kindName,
        CancellationToken cancellationToken)
    {
        var messageType = MessageTypeName.Format(typeof(T));
        var call = $"{method}<{messageType}>";
        var clock = TestClockFor(call);
        var runtime = _services.GetRequiredService<IMessagingRuntime>();

        await StepToAsync(clock, NextDue, cancellationToken).ConfigureAwait(false);

        DateTimeOffset NextDue()
        {
            var due = _recorder
                .Parked()
                .Where(p => p.Kind == kind && IsOfType<T>(runtime, p.Event))
                .Select(p => (DateTimeOffset?)p.Due)
                .Min();

            return due
                ?? throw ThrowHelper.NothingParked(
                    call,
                    kindName,
                    messageType,
                    _recorder.RenderParked(clock.GetUtcNow()));
        }
    }

    // Waits for the host to be idle, reads the target, and then stops at each due time of a parked
    // message on the way to it, until the host is idle at the target.
    private async Task StepToAsync(
        FakeTimeProvider clock,
        Func<DateTimeOffset> target,
        CancellationToken cancellationToken)
    {
        await _recorder.WaitUntilIdleAsync(cancellationToken).ConfigureAwait(false);

        var end = target();
        DateTimeOffset next;

        do
        {
            next = _recorder.Parked().Select(p => p.Due).Append(end).Min();

            await MoveAsync(clock, next, cancellationToken).ConfigureAwait(false);
            await _recorder.WaitUntilIdleAsync(cancellationToken).ConfigureAwait(false);
        }
        while (next < end);
    }

    // The timers of the clock fire on the thread that moves it. On a scheduler of its own, what
    // waits for one continues on the thread pool, so one handler cannot hold back another one.
    private static Task MoveAsync(
        FakeTimeProvider clock,
        DateTimeOffset time,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return Task.Factory.StartNew(
            () =>
            {
                var amount = time - clock.GetUtcNow();

                if (amount > TimeSpan.Zero)
                {
                    clock.Advance(amount);
                }
            },
            CancellationToken.None,
            TaskCreationOptions.DenyChildAttach,
            s_clockScheduler);
    }

    private static bool IsOfType<T>(IMessagingRuntime runtime, HarnessEvent item)
        => item.Envelope is { } envelope
            && EnvelopeReader.TypeOf(runtime, envelope) is { } type
            && typeof(T).IsAssignableFrom(type.RuntimeType);

    // Never fails: the recorder keeps the exception for the test.
    private async Task RunRedeliveryAsync(
        ReceiveEndpoint endpoint,
        HarnessEvent redelivery,
        int generation)
    {
        try
        {
            // The token of the caller covers the start only.
            var running = endpoint.RedeliverAsync(
                redelivery.Envelope!,
                redelivery.Consumer!,
                redelivery.DeliveryId!,
                CancellationToken.None);

            // The endpoint has counted the delivery, so a later reset sees it. This also starts
            // a redelivery that waits before its receive scope opens.
            redelivery.Started!.TrySetResult();

            await running.ConfigureAwait(false);
            _recorder.EndRedelivery(redelivery, generation, exception: null);
        }
        catch (Exception ex)
        {
            _recorder.EndRedelivery(redelivery, generation, ex);
        }
    }

    // A transport that is not started is not cleared, so it cannot refuse.
    private static void ThrowIfQueuesCannotBeEmptied(IMessagingRuntime runtime)
    {
        foreach (var transport in runtime.Transports)
        {
            if (transport is { IsStarted: true, CanClearMessages: false })
            {
                throw ThrowHelper.ResetNotSupported(transport.Name);
            }
        }
    }

    private Published<T>[] ReadPublished<T>(string call)
        => Read<T, Published<T>>(
            OutgoingKind.Published,
            call,
            static (message, sent) => new(message, sent.Envelope, sent.ViaOutbox));

    private Sent<T>[] ReadSent<T>(string call)
        => Read<T, Sent<T>>(
            OutgoingKind.Sent,
            call,
            static (message, sent) => new(message, sent.Envelope, sent.ViaOutbox));

    private Requested<T>[] ReadRequested<T>(string call)
        => Read<T, Requested<T>>(
            OutgoingKind.Requested,
            call,
            static (message, sent) => new(message, sent.Envelope));

    private Scheduled<T>[] ReadScheduled<T>(string call)
        => Read<T, Scheduled<T>>(
            OutgoingKind.Scheduled,
            call,
            static (message, sent)
                => new(message, sent.Envelope, sent.Envelope.ScheduledTime!.Value));

    private Replied<T>[] ReadReplied<T>(string call)
        => Read<T, Replied<T>>(
            OutgoingKind.Replied,
            call,
            static (message, sent) => new(message, sent.Envelope));

    private Consumed<T>[] ReadConsumed<T>(string call)
        => Read<T, Consumed<T>>(
            AttemptKind.Consumed,
            call,
            covers: null,
            static ended => ended.Message,
            (message, ended)
                => new(message, ended.Envelope!, ended.Handler!, ended.Attempt!.Value)
                {
                    Recorded = new(_recorder, ended)
                });

    private Failed<T>[] ReadFailed<T>(
        string call,
        Predicate<object?> covers,
        Func<AttemptEntry, object?> messageOf)
        => Read<T, Failed<T>>(
            AttemptKind.Failed,
            call,
            covers,
            messageOf,
            static (message, ended) => new(
                message,
                ended.Envelope!,
                ended.Handler!,
                ended.Attempt!.Value,
                ended.Exception!));

    private DeadLettered<T>[] ReadDeadLettered<T>(string call, Predicate<object?> covers)
        => Read<T, DeadLettered<T>>(
            AttemptKind.DeadLettered,
            call,
            covers,
            static dead => dead.Message,
            static (message, dead)
                => new(message, dead.Envelope!, dead.Handler!, dead.Exception!));

    private Skipped<T>[] ReadSkipped<T>(
        string call,
        Predicate<object?> covers,
        Func<AttemptEntry, object?> messageOf)
        => Read<T, Skipped<T>>(
            AttemptKind.Skipped,
            call,
            covers,
            messageOf,
            static (message, skipped) => new(message, skipped.Envelope!));

    // The messages whose entries the call marks as read, or null when it marks none.
    private TEntry[] Read<T, TEntry>(
        AttemptKind kind,
        string call,
        Predicate<object?>? covers,
        Func<AttemptEntry, object?> messageOf,
        Func<T, AttemptEntry, TEntry> entry)
    {
        ThrowIfUnusable($"{call}()");
        ThrowIfQueueDeliveriesAreNotReported(call);

        var attempts = covers is null
            ? _recorder.Attempts(kind, call)
            : _recorder.ReadAndMark(kind, call, covers);

        var entries = new List<TEntry>();
        foreach (var ended in attempts)
        {
            if (messageOf(ended) is T message)
            {
                entries.Add(entry(message, ended));
            }
        }

        return [.. entries];
    }

    private TEntry[] Read<T, TEntry>(
        OutgoingKind kind,
        string call,
        Func<T, OutgoingMessage, TEntry> entry)
    {
        ThrowIfUnusable($"{call}()");
        ThrowIfQueueDeliveriesAreNotReported(call);

        var entries = new List<TEntry>();
        foreach (var sent in _recorder.Outgoing(kind, call))
        {
            if (sent.Message is T message)
            {
                entries.Add(entry(message, sent));
            }
        }

        return [.. entries];
    }
}
