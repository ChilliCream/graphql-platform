// To start one local Kafka broker:
// $ docker run -d --name mocha-kafka -p 9092:9092 apache/kafka:4.1.0
//
// To run without a project file:
// #:sdk Microsoft.NET.Sdk.Web
// #:property PublishAot=false
// #:package Mocha@17.*
// #:package Mocha.Hosting@17.*
// #:package Mocha.Transport.Kafka@17.*
// $ dotnet run Kafka.cs

using Mocha;
using Mocha.Hosting;
using Mocha.Transport.Kafka;

var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddMessageBus()
    // Events with the same key go to the same partition, and order only holds within a partition.
    .AddMessage<OrderPlaced>(message => message
        .UsePartitionKey<OrderPlaced>(order => order.OrderId.ToString())
        .Publish(route => route.ToKafkaTopic("orders")))
    .AddConsumer<BillingConsumer>()
    .AddKafka(transport =>
    {
        transport.BootstrapServers("localhost:9092");

        // Partitions are handled in parallel, the records of one partition one after another.
        // The number only applies when the topic is created. An existing topic is not changed.
        transport.DeclareTopic("orders").Partitions(3);

        transport
            // The broker remembers for each group how far it has read.
            .Stream("orders", group: "billing")
            .Consumer<BillingConsumer>()
            // Where to start when the broker remembers nothing about the group.
            .StartFrom(StreamPosition.Earliest)
            // Copies a failed record to the topic 'orders_billing_error' and goes on. After 10
            // of them without a success in between, the next one blocks its partition instead.
            .OnFailure(failure => failure.DeadLetter());
    });

// Do not call 'AddHealthCheck()' on the message bus: Kafka cannot answer the request it sends.
builder.Services.AddHealthChecks().AddMessageBus();

var app = builder.Build();

app.MapHealthChecks("/health");

// Publishes three events of one order. They are billed in this order.
app.MapGet("/orders", async (IMessageBus bus, CancellationToken cancellationToken) =>
{
    var orderId = Guid.NewGuid();

    for (var sequence = 1; sequence <= 3; sequence++)
    {
        await bus.PublishAsync(new OrderPlaced(orderId, sequence, 49.99m), cancellationToken);
    }

    return Results.Ok(new { OrderId = orderId });
});

// Publishes an event that cannot be billed. To read it from the error topic:
// $ docker exec mocha-kafka /opt/kafka/bin/kafka-console-consumer.sh \
//     --bootstrap-server localhost:9092 --topic orders_billing_error \
//     --from-beginning --property print.headers=true
app.MapGet("/orders/invalid", async (IMessageBus bus, CancellationToken cancellationToken) =>
{
    var orderId = Guid.NewGuid();

    await bus.PublishAsync(new OrderPlaced(orderId, 1, 0m), cancellationToken);

    return Results.Ok(new { OrderId = orderId });
});

app.Run();

// --- Domain ---

public sealed record OrderPlaced(Guid OrderId, int Sequence, decimal Amount);

// --- Consumers ---

// An 'IConsumer' gets the consume context, which has the Kafka record. An 'IEventHandler' does not.
public sealed class BillingConsumer(ILogger<BillingConsumer> logger) : IConsumer<OrderPlaced>
{
    public ValueTask ConsumeAsync(IConsumeContext<OrderPlaced> context)
    {
        var order = context.Message;
        var record = context.Features.Get<StreamRecordFeature>()!;

        if (order.Amount <= 0)
        {
            throw new InvalidOperationException($"Order '{order.OrderId}' has nothing to bill.");
        }

        logger.LogInformation(
            "Billed event {Sequence} of order {OrderId} (partition {Partition}, offset {Offset})",
            order.Sequence,
            order.OrderId,
            record.Partition,
            record.Offset);

        return ValueTask.CompletedTask;
    }
}
