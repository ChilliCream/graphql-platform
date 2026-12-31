using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Mocha.Transport.InMemory;

namespace Mocha.Testing.Tests.Harness;

public sealed record OrderPlaced(string Id);

public sealed class OrderPlacedHandler(OrderPlacedScript script) : IEventHandler<OrderPlaced>
{
    public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        => script.RunAsync(cancellationToken);
}

/// <summary>
/// What the handler does on each of its attempts. A test holds it or lets it fail.
/// </summary>
public sealed class OrderPlacedScript
{
    private readonly SemaphoreSlim _entered = new(0);
    private readonly SemaphoreSlim _released = new(0);
    private int _attempts;

    public int Failures { get; set; }

    public bool Holds { get; set; }

    public Task EnteredAsync(CancellationToken cancellationToken)
        => _entered.WaitAsync(cancellationToken);

    public void Release() => _released.Release();

    public async ValueTask RunAsync(CancellationToken cancellationToken)
    {
        if (++_attempts <= Failures)
        {
            throw new InvalidOperationException("declined");
        }

        _entered.Release();
        if (Holds)
        {
            await _released.WaitAsync(cancellationToken);
        }
    }
}

/// <summary>
/// An observer behind the listener of the harness: when it sees an event, the harness has
/// recorded it.
/// </summary>
internal sealed class DeliverySignals : MessagingDiagnosticEventListener, IMessageDeliveryObserver
{
    private readonly ConcurrentDictionary<MessageDeliveryKind, SemaphoreSlim> _seen = [];

    public Action<MessageDeliveryKind>? Observing { get; set; }

    public void OnDelivery(in MessageDeliveryEvent delivery)
    {
        Observing?.Invoke(delivery.Kind);
        Signal(delivery.Kind).Release();
    }

    public Task SeenAsync(MessageDeliveryKind kind, CancellationToken cancellationToken)
        => Signal(kind).WaitAsync(cancellationToken);

    private SemaphoreSlim Signal(MessageDeliveryKind kind)
        => _seen.GetOrAdd(kind, static _ => new SemaphoreSlim(0));
}

internal sealed class HarnessTestHost : IAsyncDisposable
{
    private readonly ServiceProvider _provider;
    private readonly IHostedService[] _services;

    private HarnessTestHost(ServiceProvider provider, IHostedService[] services)
    {
        _provider = provider;
        _services = services;
    }

    public OrderPlacedScript Script => _provider.GetRequiredService<OrderPlacedScript>();

    public HarnessRecorder Recorder => _provider.GetRequiredService<HarnessRecorder>();

    public DeliverySignals Signals => _provider.GetRequiredService<DeliverySignals>();

    public IMessagingRuntime Runtime => _provider.GetRequiredService<IMessagingRuntime>();

    public static async Task<HarnessTestHost> StartAsync(
        CancellationToken cancellationToken,
        TimeProvider? clock = null,
        Action<IMessageBusHostBuilder>? configure = null,
        bool withErrorQueue = false)
    {
        var services = new ServiceCollection();
        if (clock is not null)
        {
            services.AddSingleton(clock);
        }

        var signals = new DeliverySignals();
        services.AddSingleton(signals);
        services.AddSingleton<OrderPlacedScript>();
        services.AddSingleton<HarnessRecorder>();
        var bus = services
            .AddMessageBus()
            .AddDiagnosticEventListener<HarnessListener>()
            .AddDiagnosticEventListener(signals)
            .AddEventHandler<OrderPlacedHandler>();
        configure?.Invoke(bus);
        bus.AddInMemory(
            transport =>
            {
                // The conventions of the in-memory transport give a queue no error queue.
                if (withErrorQueue)
                {
                    transport
                        .Queue("orders")
                        .Handler<OrderPlacedHandler>()
                        .FaultEndpoint(new Uri("memory:///q/orders_error"));
                }
            });

        var provider = services.BuildServiceProvider(validateScopes: true);
        var hosted = provider.GetServices<IHostedService>().ToArray();
        foreach (var service in hosted)
        {
            await service.StartAsync(cancellationToken);
        }

        return new HarnessTestHost(provider, hosted);
    }

    public async Task SendAsync(Func<IMessageBus, ValueTask> send)
    {
        await using var scope = _provider.CreateAsyncScope();
        await send(scope.ServiceProvider.GetRequiredService<IMessageBus>());
    }

    public PendingWorkKind[] PendingKinds()
        => [.. Recorder.Pending().Select(p => p.Kind)];

    public async ValueTask DisposeAsync()
    {
        foreach (var service in _services.AsEnumerable().Reverse())
        {
            await service.StopAsync(CancellationToken.None);
        }

        await _provider.DisposeAsync();
    }
}
