import type { ReactNode } from "react";

import { CSharpSnippet } from "@/src/components/CSharpSnippet";

/* ============================================================================
   Standalone code blocks for the sections. The animated visuals contain no
   code; below xl each section shows one compact snippet beside its prose, and
   from xl up a full-width band shows the same code split into titled panels
   (message / dispatch / handler implementation).
============================================================================ */

interface WideGridProps {
  readonly three?: boolean;
  readonly children: ReactNode;
}

/** From xl the code band shows 2 panels side by side; 3-panel bands widen to
 * a full 3-up row on very wide screens (the third panel spans below xl-2col).
 */
function WideGrid({ three, children }: WideGridProps) {
  return (
    <div
      className={`grid grid-cols-1 gap-4 xl:grid-cols-2 ${three ? "min-[1900px]:grid-cols-3" : ""}`}
    >
      {children}
    </div>
  );
}

interface SpanLastProps {
  readonly children: ReactNode;
}

function SpanLast({ children }: SpanLastProps) {
  return (
    <div className="min-[1900px]:col-span-1 xl:col-span-2">{children}</div>
  );
}

/* ============================================================================
   Mediator
============================================================================ */

const MEDIATOR_COMMAND = `public record PlaceOrderCommand(
    Guid ProductId, int Quantity)
    : ICommand<PlaceOrderResult>;`;

const MEDIATOR_DISPATCH = `var result = await sender.SendAsync(
    new PlaceOrderCommand(productId, 2), ct);`;

const MEDIATOR_HANDLER = `public class PlaceOrderCommandHandler(AppDbContext db)
    : ICommandHandler<PlaceOrderCommand, PlaceOrderResult>
{
    public async ValueTask<PlaceOrderResult> HandleAsync(
        PlaceOrderCommand command, CancellationToken ct)
    {
        // create the order, return the result
    }
}`;

export function MediatorSnippet() {
  return <CSharpSnippet code={`${MEDIATOR_COMMAND}\n\n${MEDIATOR_DISPATCH}`} />;
}

export function MediatorCodeWide() {
  return (
    <WideGrid three>
      <CSharpSnippet title="The command" code={MEDIATOR_COMMAND} />
      <CSharpSnippet title="Dispatch" code={MEDIATOR_DISPATCH} />
      <SpanLast>
        <CSharpSnippet title="The handler" code={MEDIATOR_HANDLER} />
      </SpanLast>
    </WideGrid>
  );
}

/* ============================================================================
   Broadcast
============================================================================ */

const PUBLISH_EVENT = `public sealed record OrderPlaced(
    Guid OrderId, decimal Amount);`;

const PUBLISH_CALL = `await bus.PublishAsync(orderPlaced, ct);`;

const PUBLISH_HANDLER = `public class OrderPlacedHandler(AppDbContext db)
    : IEventHandler<OrderPlaced>
{
    public async ValueTask HandleAsync(
        OrderPlaced message, CancellationToken ct)
    {
        // react on this service's schedule
    }
}`;

export function PublishSnippet() {
  return <CSharpSnippet code={PUBLISH_CALL} />;
}

export function PublishCodeWide() {
  return (
    <WideGrid three>
      <CSharpSnippet title="The event" code={PUBLISH_EVENT} />
      <CSharpSnippet title="Publish" code={PUBLISH_CALL} />
      <SpanLast>
        <CSharpSnippet title="A subscriber" code={PUBLISH_HANDLER} />
      </SpanLast>
    </WideGrid>
  );
}

/* ============================================================================
   Send
============================================================================ */

const SEND_COMMAND = `public sealed record ReserveInventoryCommand(
    Guid OrderId);`;

const SEND_CALL = `await bus.SendAsync(
    new ReserveInventoryCommand(orderId), ct);`;

const SEND_HANDLER = `public class ReserveInventoryHandler(Warehouse wh)
    : IEventRequestHandler<ReserveInventoryCommand>
{
    public async ValueTask HandleAsync(
        ReserveInventoryCommand command,
        CancellationToken ct)
    {
        // runs later, on the queue's time
    }
}`;

export function SendSnippet() {
  return <CSharpSnippet code={SEND_CALL} />;
}

export function SendCodeWide() {
  return (
    <WideGrid three>
      <CSharpSnippet title="The command" code={SEND_COMMAND} />
      <CSharpSnippet title="Send" code={SEND_CALL} />
      <SpanLast>
        <CSharpSnippet title="The handler" code={SEND_HANDLER} />
      </SpanLast>
    </WideGrid>
  );
}

/* ============================================================================
   Request / reply
============================================================================ */

const REQUEST_MESSAGE = `public sealed record GetProductRequest(Guid Id)
    : IEventRequest<ProductResponse>;`;

const REQUEST_CALL = `var product = await bus.RequestAsync(
    new GetProductRequest(id), ct);`;

const REQUEST_HANDLER = `public class GetProductHandler(Catalog catalog)
    : IEventRequestHandler<
        GetProductRequest, ProductResponse>
{
    public async ValueTask<ProductResponse> HandleAsync(
        GetProductRequest request, CancellationToken ct)
    {
        // the returned value rides back as the reply
    }
}`;

export function RequestSnippet() {
  return <CSharpSnippet code={REQUEST_CALL} />;
}

export function RequestCodeWide() {
  return (
    <WideGrid three>
      <CSharpSnippet title="The request" code={REQUEST_MESSAGE} />
      <CSharpSnippet title="Ask" code={REQUEST_CALL} />
      <SpanLast>
        <CSharpSnippet title="The handler" code={REQUEST_HANDLER} />
      </SpanLast>
    </WideGrid>
  );
}

/* ============================================================================
   Batches
============================================================================ */

const BATCH_REGISTRATION = `.AddBatchHandler<OrderPlacedBatchHandler>(
    o => o.MaxBatchSize = 100);`;

const BATCH_HANDLER = `public class OrderPlacedBatchHandler(AppDbContext db)
    : IBatchEventHandler<OrderPlaced>
{
    public async ValueTask HandleAsync(
        IMessageBatch<OrderPlaced> batch,
        CancellationToken ct)
    {
        // one call, up to 100 messages
    }
}`;

export function BatchSnippet() {
  return <CSharpSnippet code={BATCH_REGISTRATION} />;
}

export function BatchCodeWide() {
  return (
    <WideGrid>
      <CSharpSnippet title="Registration" code={BATCH_REGISTRATION} />
      <CSharpSnippet title="The handler" code={BATCH_HANDLER} />
    </WideGrid>
  );
}

/* ============================================================================
   Scheduling
============================================================================ */

const SCHEDULE_CALL = `var result = await bus.SchedulePublishAsync(
    new SendWelcomeEmail(userId),
    DateTimeOffset.UtcNow.AddMinutes(30), ct);`;

const SCHEDULE_CANCEL = `// still cancellable until it is dispatched
await bus.CancelScheduledMessageAsync(
    result.Token!, ct);`;

export function ScheduleSnippet() {
  return <CSharpSnippet code={SCHEDULE_CALL} />;
}

export function ScheduleCodeWide() {
  return (
    <WideGrid>
      <CSharpSnippet title="Schedule" code={SCHEDULE_CALL} />
      <CSharpSnippet title="Cancel" code={SCHEDULE_CANCEL} />
    </WideGrid>
  );
}

/* ============================================================================
   Topology
============================================================================ */

const TOPOLOGY_DEFAULT = `builder.Services
    .AddMessageBus()
    .AddOrderService()
    .AddRabbitMQ();

// exchanges, queues, and bindings are derived
// from your handlers, validated at startup`;

const TOPOLOGY_OPT_OUT = `.AddRabbitMQ(transport =>
{
    transport
        .DeclareExchange("region-events")
        .Type(RabbitMQExchangeType.Topic)
        .Durable();

    transport.Queue("orders")
        .BindExplicitly()
        .MaxConcurrency(10);
});`;

export function TopologySnippet() {
  return <CSharpSnippet code={TOPOLOGY_DEFAULT} />;
}

export function TopologyCodeWide() {
  return (
    <WideGrid>
      <CSharpSnippet title="The default" code={TOPOLOGY_DEFAULT} />
      <CSharpSnippet title="Opt out" code={TOPOLOGY_OPT_OUT} />
    </WideGrid>
  );
}

/* ============================================================================
   Transports
============================================================================ */

const TRANSPORTS_REGISTRATION = `builder.Services
    .AddMessageBus()
    .AddOrderService() // source-generated
    .AddRabbitMQ(t => t.IsDefaultTransport())
    .AddEventHub(t =>
        t.Handler<DeviceTelemetryHandler>());`;

const TRANSPORTS_HANDLER = `public class DeviceTelemetryHandler(Ingest ingest)
    : IEventHandler<DeviceTelemetry>
{
    public async ValueTask HandleAsync(
        DeviceTelemetry message, CancellationToken ct)
    {
        // same shape, different transport
    }
}`;

export function TransportsSnippet() {
  return <CSharpSnippet code={TRANSPORTS_REGISTRATION} />;
}

export function TransportsCodeWide() {
  return (
    <WideGrid>
      <CSharpSnippet title="Registration" code={TRANSPORTS_REGISTRATION} />
      <CSharpSnippet title="The claimed handler" code={TRANSPORTS_HANDLER} />
    </WideGrid>
  );
}
