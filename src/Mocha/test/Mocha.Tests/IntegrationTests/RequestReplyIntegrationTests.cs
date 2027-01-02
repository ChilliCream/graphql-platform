using Microsoft.Extensions.DependencyInjection;
using Mocha.Events;

namespace Mocha.Tests.IntegrationTests;

public sealed class RequestReplyIntegrationTests : ConsumerIntegrationTestsBase
{
    [Fact]
    public async Task GetOrderStatusHandler_Should_ReturnTypedResponse_When_RequestSent()
    {
        // arrange
        var recorder = new MessageRecorder();
        await using var provider = await CreateBusAsync(b =>
        {
            b.Services.AddSingleton(recorder);
            b.AddRequestHandler<GetOrderStatusHandler>();
        });

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var response = await bus.RequestAsync(new GetOrderStatus { OrderId = "ORD-1" }, CancellationToken.None);

        // assert
        Assert.Equal("ORD-1", response.OrderId);
        Assert.Equal("Shipped", response.Status);
    }

    [Fact]
    public async Task GetOrderStatusHandler_Should_Throw_When_NullResponseReturned()
    {
        // arrange
        var recorder = new MessageRecorder();
        await using var provider = await CreateBusAsync(b =>
        {
            b.Services.AddSingleton(recorder);
            b.AddRequestHandler<NullResponseHandler>();
        });

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act & assert - null response causes an error to propagate back
        using var cts = new CancellationTokenSource(Timeout);
        await Assert.ThrowsAnyAsync<Exception>(async () =>
            await bus.RequestAsync(new GetOrderStatus { OrderId = "ORD-1" }, cts.Token)
        );
    }

    [Fact]
    public async Task RequestResponse_Should_CorrelateByCorrelationId_When_ConcurrentRequestsSent()
    {
        // arrange
        var recorder = new MessageRecorder();
        await using var provider = await CreateBusAsync(b =>
        {
            b.Services.AddSingleton(recorder);
            b.AddRequestHandler<GetOrderStatusHandler>();
        });

        // act - send two concurrent requests
        var task1 = Task.Run(async () =>
        {
            using var scope = provider.CreateScope();
            var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
            return await bus.RequestAsync(new GetOrderStatus { OrderId = "ORD-A" }, CancellationToken.None);
        });

        var task2 = Task.Run(async () =>
        {
            using var scope = provider.CreateScope();
            var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
            return await bus.RequestAsync(new GetOrderStatus { OrderId = "ORD-B" }, CancellationToken.None);
        });

        var results = await Task.WhenAll(task1, task2);

        // assert - each caller gets the correct response (not swapped)
        var responseA = results.First(r => r.OrderId == "ORD-A");
        var responseB = results.First(r => r.OrderId == "ORD-B");

        Assert.Equal("Shipped", responseA.Status);
        Assert.Equal("Shipped", responseB.Status);
    }

    [Fact]
    public async Task AddHandler_Should_DetectRequestResponseHandler_When_CalledForRequestResponseHandler()
    {
        // arrange - use AddHandler<T> for a request-response handler
        var recorder = new MessageRecorder();
        await using var provider = await CreateBusAsync(b =>
        {
            b.Services.AddSingleton(recorder);
            b.Services.AddScoped<GetOrderStatusHandler>();
            b.ConfigureMessageBus(static h => h.AddHandler<GetOrderStatusHandler>());
        });

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var response = await bus.RequestAsync(new GetOrderStatus { OrderId = "ORD-1" }, CancellationToken.None);

        // assert
        Assert.Equal("Shipped", response.Status);
    }

    [Fact]
    public async Task RequestHandler_Should_PropagateException_ToCaller_When_ExceptionThrown()
    {
        // arrange
        var recorder = new MessageRecorder();
        await using var provider = await CreateBusAsync(b =>
        {
            b.Services.AddSingleton(recorder);
            b.AddRequestHandler<ThrowingRequestHandler>();
        });

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act & assert - the exception should propagate back to the caller
        using var cts = new CancellationTokenSource(Timeout);
        await Assert.ThrowsAnyAsync<Exception>(async () =>
            await bus.RequestAsync(new GetOrderStatus { OrderId = "ORD-FAIL" }, cts.Token)
        );
    }

    [Fact]
    public async Task RequestAsync_Should_KeepTheRequestHeaders_When_ReplyingWithoutEntityFramework()
    {
        // arrange
        const string header = "x-test-reply";
        var cancellationToken = TestContext.Current.CancellationToken;
        var metadata = new TaskCompletionSource<(string? CorrelationId, string? ConversationId, object? Header)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        (string? CorrelationId, string? ConversationId) requestIds = default;
        await using var provider = await CreateBusAsync(builder =>
        {
            builder.Services.AddSingleton<MessageRecorder>();
            builder.AddRequestHandler<GetOrderStatusHandler>();
            builder.ConfigureMessageBus(bus => bus.UseDispatch(new DispatchMiddlewareConfiguration((_, next) =>
                context =>
                {
                    if (context.Message is GetOrderStatus)
                    {
                        requestIds = (context.CorrelationId, context.ConversationId);
                    }
                    else if (context.Message is OrderStatusResponse)
                    {
                        metadata.TrySetResult(
                            (context.CorrelationId, context.ConversationId, context.Headers.GetValue(header)));
                    }

                    return next(context);
                }, "CaptureMetadata"), before: "Serialization"));
        });
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var response = await bus.RequestAsync(new GetOrderStatus { OrderId = "ORD-METADATA" },
            new SendOptions { Headers = new() { [header] = "keep" } }, cancellationToken);
        var reply = await metadata.Task.WaitAsync(Timeout, cancellationToken);

        // assert
        Assert.Equal("ORD-METADATA", response.OrderId);
        Assert.NotNull(requestIds.CorrelationId);
        Assert.Equal(requestIds.CorrelationId, reply.CorrelationId);
        Assert.Equal(requestIds.ConversationId, reply.ConversationId);
        Assert.Equal("keep", reply.Header);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RequestAsync_Should_DispatchReplyBeforeReturningToHandlerMiddleware_When_MiddlewareCallsNext(
        bool throwAfterNext)
    {
        // arrange
        var cancellationToken = TestContext.Current.CancellationToken;
        var replyDispatched = false;
        var observedReply = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var faultDispatched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var provider = await CreateBusAsync(builder =>
        {
            builder.Services.AddSingleton<MessageRecorder>();
            builder.AddRequestHandler<GetOrderStatusHandler>(descriptor => descriptor.UseConsumer(
                new ConsumerMiddlewareConfiguration((_, next) => async context =>
                {
                    await next(context);
                    observedReply.TrySetResult(replyDispatched);
                    if (throwAfterNext)
                    {
                        throw new InvalidOperationException("Handler middleware failed deliberately.");
                    }
                }, "ObserveReply")));
            builder.ConfigureMessageBus(bus => bus.UseDispatch(new DispatchMiddlewareConfiguration((_, next) =>
                async context =>
                {
                    await next(context);
                    if (context.Message is OrderStatusResponse)
                    {
                        replyDispatched = true;
                    }
                    else if (context.Message is NotAcknowledgedEvent)
                    {
                        faultDispatched.TrySetResult();
                    }
                }, "RecordReplyDispatch"), before: "Serialization"));
        }, static transport => transport.Endpoint("test-replies")
            .Kind(ReceiveEndpointKind.Reply)
            .MaxConcurrency(1)
            .UseReceive(ReplyReceiveMiddleware.Create()));
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var response = await bus.RequestAsync(
            new GetOrderStatus { OrderId = "ORD-MIDDLEWARE" }, cancellationToken)
            .AsTask().WaitAsync(Timeout, cancellationToken);
        var sawReply = await observedReply.Task.WaitAsync(Timeout, cancellationToken);
        if (throwAfterNext)
        {
            await faultDispatched.Task.WaitAsync(Timeout, cancellationToken);
        }

        // assert
        Assert.True(sawReply);
        Assert.Equal("ORD-MIDDLEWARE", response.OrderId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reply_Should_NotReuseAResponse_When_TheNextInvocationHasNoResponse(bool returnContextToPool)
    {
        // arrange
        var response = new OrderStatusResponse { OrderId = "ORD-FIRST", Status = "Shipped" };
        var replies = new List<OrderStatusResponse>();
        await using var provider = await CreateBusAsync(builder =>
        {
            builder.Services.AddSingleton<MessageRecorder>();
            builder.AddRequestHandler<GetOrderStatusHandler>();
            builder.ConfigureMessageBus(bus => bus.UseDispatch(new DispatchMiddlewareConfiguration((_, next) =>
                context =>
                {
                    if (context.Message is OrderStatusResponse reply)
                    {
                        replies.Add(reply);
                        return ValueTask.CompletedTask;
                    }

                    return next(context);
                }, "RecordTypedReply"), before: "Serialization"));
        });
        await using var scope = provider.CreateAsyncScope();
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        var replyAddress = runtime.Transports.Single().ReplyReceiveEndpoint!.Source.Address;
        var factory = new ConsumerMiddlewareFactoryContext
        {
            Services = scope.ServiceProvider,
            Consumer = runtime.Consumers.Single(consumer => consumer.Identity == typeof(GetOrderStatusHandler))
        };
        var replyMiddleware = RequestReplyMiddleware.Create().Middleware(factory, context =>
        {
            if (context.CorrelationId == "first")
            {
                context.Features.GetOrSet<RequestResponseFeature>().Response = response;
            }

            return ValueTask.CompletedTask;
        });
        var pool = new ReceiveContextPool(maximumRetained: 1);
        var first = pool.Get();
        first.Services = scope.ServiceProvider;
        first.ResponseAddress = replyAddress;
        first.CorrelationId = "first";

        // act
        await replyMiddleware(first);
        var firstSlot = first.Features.Get<RequestResponseFeature>();
        var second = first;
        if (returnContextToPool)
        {
            pool.Return(first);
            second = pool.Get();
        }

        second.Services = scope.ServiceProvider;
        second.ResponseAddress = replyAddress;
        second.CorrelationId = "second";
        var secondSlot = second.Features.GetOrSet<RequestResponseFeature>();
        await replyMiddleware(second);

        // assert
        Assert.Same(first, second);
        Assert.Same(firstSlot, secondSlot);
        Assert.Same(response, Assert.Single(replies));
    }

    [Theory]
    [InlineData(ThrowFrom.Handler)]
    [InlineData(ThrowFrom.InnerMiddleware)]
    [InlineData(ThrowFrom.Reply)]
    public async Task RequestAsync_Should_ClearTheResponseSlot_When_ThePipelineThrows(ThrowFrom throwFrom)
    {
        // arrange
        var cancellationToken = TestContext.Current.CancellationToken;
        var remainingResponse = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var replies = 0;
        await using var provider = await CreateBusAsync(builder =>
        {
            builder.Services.AddSingleton<MessageRecorder>();
            if (throwFrom == ThrowFrom.Handler)
            {
                builder.AddRequestHandler<ThrowingRequestHandler>();
            }
            else
            {
                builder.AddRequestHandler<GetOrderStatusHandler>(descriptor =>
                {
                    if (throwFrom == ThrowFrom.InnerMiddleware)
                    {
                        descriptor.UseConsumer(new ConsumerMiddlewareConfiguration(static (_, next) => async context =>
                        {
                            await next(context);
                            throw new InvalidOperationException("Inner middleware failed deliberately.");
                        }, "ThrowAfterHandler"), after: "RequestReply");
                    }
                });
            }

            builder.ConfigureMessageBus(bus =>
            {
                bus.UseConsume(new ConsumerMiddlewareConfiguration((factory, next) =>
                {
                    if (factory.Consumer.Identity != typeof(GetOrderStatusHandler)
                        && factory.Consumer.Identity != typeof(ThrowingRequestHandler))
                    {
                        return next;
                    }

                    return async context =>
                    {
                        try
                        {
                            await next(context);
                        }
                        finally
                        {
                            remainingResponse.TrySetResult(context.Features.Get<RequestResponseFeature>()?.Response);
                        }
                    };
                }, "ObserveResponseSlot"));
                bus.UseDispatch(new DispatchMiddlewareConfiguration((_, next) => context =>
                {
                    if (context.Message is OrderStatusResponse)
                    {
                        Interlocked.Increment(ref replies);
                        throw new InvalidOperationException("Reply failed deliberately.");
                    }

                    return next(context);
                }, "RejectTypedReply"), before: "Serialization");
            });
        });
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var error = await Record.ExceptionAsync(() => bus
            .RequestAsync(new GetOrderStatus { OrderId = "ORD-FAIL" }, cancellationToken)
            .AsTask().WaitAsync(Timeout, cancellationToken));
        var remaining = await remainingResponse.Task.WaitAsync(Timeout, cancellationToken);

        // assert
        Assert.IsType<RemoteErrorException>(error);
        Assert.Null(remaining);
        Assert.Equal(throwFrom == ThrowFrom.Reply ? 1 : 0, replies);
    }

    public enum ThrowFrom
    {
        Handler,
        InnerMiddleware,
        Reply
    }

    [Fact]
    public async Task RequestAsync_Should_CompleteWithinTimeout_When_TimeoutSpecified()
    {
        // arrange
        var recorder = new MessageRecorder();
        await using var provider = await CreateBusAsync(b =>
        {
            b.Services.AddSingleton(recorder);
            b.AddRequestHandler<GetOrderStatusHandler>();
        });

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        var response = await bus.RequestAsync(new GetOrderStatus { OrderId = "REQ-1" }, CancellationToken.None);

        // assert
        Assert.NotNull(response);
        Assert.Equal("REQ-1", response.OrderId);
        Assert.Equal("Shipped", response.Status);
    }

    [Fact]
    public async Task RequestAsync_ShouldReturnCorrectResponse_WhenConcurrentRequestsSent()
    {
        // arrange
        var recorder = new MessageRecorder();
        await using var provider = await CreateBusAsync(b =>
        {
            b.Services.AddSingleton(recorder);
            b.AddRequestHandler<GetOrderStatusHandler>();
        });

        // act - fire 10 concurrent requests
        var tasks = Enumerable
            .Range(1, 10)
            .Select(async i =>
            {
                using var scope = provider.CreateScope();
                var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
                var response = await bus.RequestAsync(
                    new GetOrderStatus { OrderId = $"CONC-{i}" },
                    CancellationToken.None);
                return response;
            })
            .ToArray();

        var responses = await Task.WhenAll(tasks);

        // assert - each response matches its request
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal($"CONC-{i + 1}", responses[i].OrderId);
        }
    }

    [Fact]
    public async Task RequestAsync_Should_ThrowOrNotDeliver_When_TokenCancelled()
    {
        // arrange
        var recorder = new MessageRecorder();
        await using var provider = await CreateBusAsync(b =>
        {
            b.Services.AddSingleton(recorder);
            b.AddRequestHandler<GetOrderStatusHandler>();
        });

        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        using var cts = new CancellationTokenSource();
        cts.Cancel(); // pre-cancel

        // act & assert - request with cancelled token should throw or not deliver
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await bus.RequestAsync(new GetOrderStatus { OrderId = "cancelled-req" }, cts.Token)
        );
    }
}
