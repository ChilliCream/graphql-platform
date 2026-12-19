namespace Mocha.Testing.Tests;

public sealed class CausalScopeTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 17, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void TryAccept_Should_FollowCausalLinks_When_ChildStartsNewConversation()
    {
        // arrange
        var scope = new CausalScope(new MessageTracker());
        var root = Event(MessageStage.DispatchStarted, "m1", "c1", attempt: 1);
        var child = Event(MessageStage.DispatchStarted, "m2", "c2", attempt: 2) with
        {
            CausationId = "m1"
        };
        var grandchild = Event(
            MessageStage.Delivery,
            "m3",
            "c2",
            delivery: MessageDeliveryKind.Enqueued);
        var foreign = Event(MessageStage.DispatchStarted, "m9", "c9", attempt: 9);

        // act
        var accepted = new[]
        {
            scope.TryAccept(Root(root, scope)),
            scope.TryAccept(child),
            scope.TryAccept(grandchild),
            scope.TryAccept(foreign)
        };

        // assert
        Assert.Equal([true, true, true, false], accepted);
    }

    [Fact]
    public void TryAccept_Should_RejectRoot_When_OriginBelongsToAnotherRun()
    {
        // arrange
        var tracker = new MessageTracker();
        var mine = new CausalScope(tracker);
        var other = new CausalScope(tracker);
        var root = Root(Event(MessageStage.DispatchStarted, "m1", "c1", attempt: 1), other);

        // act
        var accepted = mine.TryAccept(root);

        // assert
        Assert.False(accepted);
        Assert.True(other.TryAccept(root));
    }

    [Fact]
    public void TryAccept_Should_MatchCancellation_When_OnlyTokenIsKnown()
    {
        // arrange
        var scope = new CausalScope(new MessageTracker());
        scope.TryAccept(Root(Event(MessageStage.DispatchStarted, "m1", "c1", attempt: 1), scope));
        scope.TryAccept(Scheduled("t1", s_now.AddSeconds(-1)));
        var cancelled = new TrackedMessage
        {
            Host = "h",
            Bus = "b",
            Stage = MessageStage.Delivery,
            Delivery = MessageDeliveryKind.ScheduleCancelled,
            Token = "t1"
        };
        scope.TryAccept(Event(MessageStage.Dispatched, "m1", "c1", attempt: 1));
        var busyBefore = !scope.IsIdle(s_now);

        // act
        var accepted = scope.TryAccept(cancelled);

        // assert
        Assert.True(accepted);
        Assert.True(busyBefore);
        Assert.True(scope.IsIdle(s_now));
    }

    [Fact]
    public void IsIdle_Should_ParkScheduledMessage_When_ItIsNotDue()
    {
        // arrange
        var scope = new CausalScope(new MessageTracker());
        scope.TryAccept(Root(Event(MessageStage.DispatchStarted, "m1", "c1", attempt: 1), scope));
        scope.TryAccept(Scheduled("t1", s_now.AddHours(1)));
        scope.TryAccept(Event(MessageStage.Dispatched, "m1", "c1", attempt: 1));

        // act
        var now = scope.IsIdle(s_now);
        var later = scope.IsIdle(s_now.AddHours(2));
        scope.TryAccept(Released("t1"));
        var releasing = scope.IsIdle(s_now.AddHours(2));
        scope.TryAccept(Delivery(MessageDeliveryKind.TransportSent, null));

        // assert
        Assert.True(now);
        Assert.False(later);
        Assert.False(releasing);
        Assert.True(scope.IsIdle(s_now.AddHours(2)));
        Assert.False(scope.HasParkedWork);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void IsIdle_Should_FollowOutboxTransaction_When_MessageIsStaged(
        bool waitForRelay,
        bool idleAfterCommit)
    {
        // arrange
        var scope = new CausalScope(new MessageTracker()) { WaitForOutboxRelay = waitForRelay };
        scope.TryAccept(Root(Event(MessageStage.DispatchStarted, "m1", "c1", attempt: 1), scope));
        scope.TryAccept(Event(
            MessageStage.Delivery,
            "m1",
            "c1",
            delivery: MessageDeliveryKind.OutboxStaged));
        scope.TryAccept(Event(MessageStage.Dispatched, "m1", "c1", attempt: 1));
        var staged = scope.IsIdle(s_now);

        // act
        scope.TryAccept(Event(
            MessageStage.Delivery,
            "m1",
            "c1",
            delivery: MessageDeliveryKind.OutboxCommitted));
        var committed = scope.IsIdle(s_now);
        scope.TryAccept(Event(
            MessageStage.Delivery,
            "m1",
            "c1",
            delivery: MessageDeliveryKind.TransportSent));

        // assert
        Assert.False(staged);
        Assert.Equal(idleAfterCommit, committed);
        Assert.True(scope.IsIdle(s_now));
    }

    [Fact]
    public void IsIdle_Should_BecomeIdleOnlyAfterLastEvent_When_FanOutInterleavesInAnyLegalOrder()
    {
        // arrange
        var steps = new List<Step>
        {
            new(
                "dispatch-start",
                [],
                s => Root(Event(MessageStage.DispatchStarted, "m1", "c1", attempt: 1), s)),
            new("enqueue-a", ["dispatch-start"], _ => Enqueued("q/a")),
            new("enqueue-b", ["enqueue-a"], _ => Enqueued("q/b")),
            new("sent", ["enqueue-b"], _ => Delivery(MessageDeliveryKind.TransportSent, null)),
            new(
                "dispatched",
                ["sent"],
                _ => Event(MessageStage.Dispatched, "m1", "c1", attempt: 1)),
            new(
                "receive-a",
                ["dispatch-start"],
                _ => Event(MessageStage.ReceiveStarted, "m1", "c1", attempt: 2)),
            new(
                "consume-a",
                ["receive-a"],
                _ => Event(MessageStage.ConsumeStarted, "m1", "c1", attempt: 3)),
            new(
                "consumed-a",
                ["consume-a"],
                _ => Event(MessageStage.Consumed, "m1", "c1", attempt: 3)),
            new(
                "received-a",
                ["consumed-a"],
                _ => Event(MessageStage.Received, "m1", "c1", attempt: 2)),
            new("ack-a", ["received-a"], _ => Delivery(MessageDeliveryKind.Acknowledged, "q/a")),
            new(
                "receive-b",
                ["dispatch-start"],
                _ => Event(MessageStage.ReceiveStarted, "m1", "c1", attempt: 4)),
            new(
                "received-b",
                ["receive-b"],
                _ => Event(MessageStage.Received, "m1", "c1", attempt: 4)),
            new("ack-b", ["received-b"], _ => Delivery(MessageDeliveryKind.Acknowledged, "q/b"))
        };
        var orders = 0;
        var prematureIdle = new List<string>();

        // act
        foreach (var order in Orders(steps, []))
        {
            orders++;
            var scope = new CausalScope(Consuming("q/a", "q/b"));
            for (var i = 0; i < order.Count; i++)
            {
                scope.TryAccept(order[i].Create(scope));
                if (i < order.Count - 1 && scope.IsIdle(s_now))
                {
                    prematureIdle.Add(string.Join(",", order.Take(i + 1).Select(s => s.Name)));
                }
            }

            Assert.True(scope.IsIdle(s_now));
        }

        // assert
        Assert.True(orders > 100);
        Assert.Empty(prematureIdle);
    }

    private static TrackedMessage Scheduled(string token, DateTimeOffset time)
        => Event(MessageStage.Delivery, "m1", "c1", delivery: MessageDeliveryKind.Scheduled) with
        {
            Token = token,
            ScheduledTime = time
        };

    private static TrackedMessage Released(string token)
        => Event(
            MessageStage.Delivery,
            "m1",
            "c1",
            delivery: MessageDeliveryKind.ScheduleReleased) with
        {
            Token = token
        };

    [Fact]
    public void DescribePending_Should_ListWorkInFlight_When_ConsumerIsStillRunning()
    {
        // arrange
        var scope = new CausalScope(Consuming("memory://h/q/audit"));
        var dispatch = Event(MessageStage.DispatchStarted, "m1", "c1", attempt: 1) with
        {
            MessageType = typeof(Order)
        };
        var steps = new[]
        {
            Root(dispatch, scope),
            Event(MessageStage.Dispatched, "m1", "c1", attempt: 1),
            Enqueued("memory://h/q/audit"),
            Event(MessageStage.ReceiveStarted, "m1", "c1", attempt: 2) with { Endpoint = "audit" },
            Event(MessageStage.ConsumeStarted, "m1", "c1", attempt: 3) with
            {
                ConsumerName = "AuditHandler"
            }
        };

        // act
        for (var i = 0; i < steps.Length; i++)
        {
            scope.TryAccept(steps[i] with { Sequence = i + 1 });
        }

        // assert
        var nl = Environment.NewLine;
        Assert.Equal(
            "  #3 Order m1: queued on memory://h/q/audit, not yet acknowledged" + nl
                + "  #4 Order m1: receive in progress at audit" + nl
                + "  #5 Order m1: consumer AuditHandler still running" + nl,
            scope.DescribePending(s_now));
    }

    private static TrackedMessage Enqueued(string queue)
        => Delivery(MessageDeliveryKind.Enqueued, queue);

    private static TrackedMessage Delivery(MessageDeliveryKind kind, string? address)
        => Event(MessageStage.Delivery, "m1", "c1", delivery: kind) with
        {
            Destination = address,
            QueueAddress = address,
            ReportsDeliveries = true
        };

    private static MessageTracker Consuming(params string[] queues)
    {
        var tracker = new MessageTracker();
        foreach (var queue in queues)
        {
            tracker.Record(Delivery(MessageDeliveryKind.ReceiverStarted, queue));
        }

        return tracker;
    }

    private static TrackedMessage Root(TrackedMessage item, CausalScope scope)
        => item with { Origin = scope };

    private static TrackedMessage Event(
        MessageStage stage,
        string messageId,
        string conversationId,
        long? attempt = null,
        MessageDeliveryKind? delivery = null)
        => new()
        {
            Host = "h",
            Bus = "b",
            Stage = stage,
            MessageId = messageId,
            ConversationId = conversationId,
            AttemptId = attempt,
            Delivery = delivery
        };

    private static IEnumerable<List<Step>> Orders(List<Step> remaining, List<Step> done)
    {
        if (remaining.Count == 0)
        {
            yield return done;
            yield break;
        }

        foreach (var step in remaining)
        {
            if (step.After.All(name => done.Any(d => d.Name == name)))
            {
                var rest = remaining.Where(s => s != step).ToList();
                foreach (var order in Orders(rest, [.. done, step]))
                {
                    yield return order;
                }
            }
        }
    }

    private sealed record Order;

    private sealed record Step(
        string Name,
        string[] After,
        Func<CausalScope, TrackedMessage> Create);
}
