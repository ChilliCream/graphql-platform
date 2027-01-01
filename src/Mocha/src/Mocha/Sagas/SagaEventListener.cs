using Microsoft.Extensions.DependencyInjection;
using Mocha.Events;

namespace Mocha.Sagas;

/// <summary>
/// A consumer that routes incoming messages to the appropriate saga state machine for processing.
/// </summary>
/// <param name="saga">The saga definition that this consumer handles.</param>
public sealed class SagaConsumer(Saga saga) : Consumer(saga.GetType())
{
    /// <summary>
    /// Gets the saga definition that this consumer handles.
    /// </summary>
    public Saga Saga => saga;

    /// <inheritdoc />
    protected override void Configure(IConsumerDescriptor descriptor)
    {
        descriptor.Name(saga.Name);

        // Right after the retry, so that it sees every failure of an attempt, also one of the
        // commit of an outer transaction, and runs on after that commit.
        descriptor.UseConsumer(CreateTimeoutMiddleware(), after: ConsumerMiddlewares.Retry.Key);

        var hasReplyTransition = false;
        var hasAcknowledgementTransition = false;

        foreach (var state in saga.States)
        {
            foreach (var transition in state.Value.Transitions)
            {
                var eventType = transition.Key;
                var transitionKind = transition.Value.TransitionKind;

                if (transitionKind == SagaTransitionKind.Reply)
                {
                    hasReplyTransition = true;

                    // OnAnyReply (object) and OnReply<AcknowledgedEvent> already select acknowledgements.
                    hasAcknowledgementTransition |= eventType.IsAssignableFrom(typeof(AcknowledgedEvent));
                }

                descriptor.AddRoute(r =>
                {
                    r.MessageType(eventType)
                        .Kind(
                            transitionKind switch
                            {
                                SagaTransitionKind.Event => InboundRouteKind.Subscribe,
                                SagaTransitionKind.Send => InboundRouteKind.Send,
                                SagaTransitionKind.Request => InboundRouteKind.Request,
                                SagaTransitionKind.Reply => InboundRouteKind.Reply,
                                _ => throw new InvalidOperationException(
                                    $"Invalid transition kind: '{transitionKind}'")
                            });

                    if (transitionKind == SagaTransitionKind.Reply)
                    {
                        // The saga-id header marks replies to the saga's own requests, so the route
                        // selects only those. A typed reply additionally narrows by its message type.
                        r.Condition(CreateReplyCondition(eventType));
                    }
                });
            }
        }

        // A saga with a reply transition stamps its own endpoint as the reply address of every command
        // it sends. A handler without a response type replies to that address with an AcknowledgedEvent,
        // and this route selects it, so the acknowledgement reaches the saga instead of the skipped queue.
        // The saga discards the acknowledgements that no transition handles.
        if (hasReplyTransition && !hasAcknowledgementTransition)
        {
            descriptor.AddRoute(r =>
                r.MessageType(typeof(AcknowledgedEvent))
                    .Kind(InboundRouteKind.Reply)
                    .Condition(CreateReplyCondition(typeof(AcknowledgedEvent))));
        }
    }

    private ConsumerMiddlewareConfiguration CreateTimeoutMiddleware()
        => new(
            (_, next) => async context =>
            {
                try
                {
                    await next(context).ConfigureAwait(false);
                }
                catch when (context.Features.Get<SagaFeature>()
                    is { NewTimeoutToken: { } token, SagaId: { } sagaId })
                {
                    await saga
                        .CancelUncommittedTimeoutAsync(context.Services, token, sagaId)
                        .ConfigureAwait(false);
                    throw;
                }

                // Still there when an outer transaction held it back. That one is committed now.
                if (context.Features.Get<SagaFeature>() is { TimeoutCancellation: { } cancel })
                {
                    await cancel(context.GetBus(), context.CancellationToken).ConfigureAwait(false);
                }
            },
            "SagaTimeout");

    private static RouteCondition CreateReplyCondition(Type eventType)
    {
        // The saga-id header is the discriminator: only replies to the saga's own requests carry it,
        // so the route never selects a non saga (RPC) reply on the shared reply endpoint.
        var sagaId = new HeaderPresentCondition<string>(SagaContextData.SagaId);

        // OnAnyReply routes successful replies to the saga consumer. Fault notifications are
        // selected only by an explicit OnFault route.
        if (eventType == typeof(object))
        {
            return AndCondition.Create(sagaId, NotFaultCondition.Instance);
        }

        // A typed OnReply<T> requires the saga-id and, when the received message resolves a message
        // type, requires it to match the reply type. A reply with no resolved message type still
        // selects the route on the saga-id alone.
        return AndCondition.Create(sagaId, new MessageTypeCondition(eventType, optional: true));
    }

    /// <inheritdoc />
    public override ConsumerDescription Describe()
    {
        return new ConsumerDescription(
            Urn,
            Name,
            DescriptionHelpers.GetTypeName(Identity),
            Identity.FullName,
            saga.Name,
            false,
            Configuration?.Source ?? saga.Configuration?.Source);
    }

    /// <inheritdoc />
    protected override async ValueTask ConsumeAsync(IConsumeContext context)
    {
        var sagaFeature = context.Features.GetOrSet<SagaFeature>();
        var ct = context.CancellationToken;
        sagaFeature.Begin();
        sagaFeature.PendingDispatches.Clear();

        try
        {
            sagaFeature.Store ??= context.Services.GetRequiredService<ISagaStore>();
            var transaction = await sagaFeature.Store.StartTransactionAsync(ct).ConfigureAwait(false);
            await using var transactionDisposal = transaction.ConfigureAwait(false);
            await saga.HandleEvent(context).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            sagaFeature.Complete(saga, sagaFeature.Outcome);

            // Reported before the dispatches, so a fast answer cannot run the next step first.
            ReportStep(context, sagaFeature, isCommitted: !transaction.IsNested);

            var bus = context.GetBus();

            // Cancelled first, so that a failing dispatch does not keep the timeout. An outer
            // transaction can still roll this step back, so then the cancel waits for its commit.
            if (!transaction.IsNested && sagaFeature.TimeoutCancellation is { } cancel)
            {
                sagaFeature.TimeoutCancellation = null;
                await cancel(bus, ct).ConfigureAwait(false);
            }

            // Replies must see the state that handles them.
            foreach (var dispatch in sagaFeature.PendingDispatches)
            {
                await dispatch(bus, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (sagaFeature.Result is null)
        {
            if (sagaFeature.State is { } state && sagaFeature.Store.IsConflict(ex))
            {
                // The repeat of a creating step runs on the instance that exists.
                if (sagaFeature.PreviousState is null)
                {
                    context.Features.GetOrSet<RetryFeature>().CreatedSagaId = state.Id;
                }

                sagaFeature.Conflict = ex;
            }

            // A middleware can swallow the exception, and a failed step cancels nothing.
            sagaFeature.TimeoutCancellation = null;
            sagaFeature.Complete(saga, SagaOutcome.Faulted);
            throw;
        }
    }

    private void ReportStep(IConsumeContext context, SagaFeature feature, bool isCommitted)
    {
        if (context.Runtime.GetDeliveryObservers() is not { } observers
            || feature.Result is not { Outcome: SagaOutcome.Saved or SagaOutcome.Removed } result)
        {
            return;
        }

        observers.Report(
            new MessageDeliveryEvent(
                MessageDeliveryKind.SagaTransitioned,
                context,
                context.Envelope)
            {
                SagaStep = new SagaStep(saga, feature.State!, result, isCommitted)
            });
    }
}
