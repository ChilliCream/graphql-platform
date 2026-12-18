using Microsoft.Extensions.DependencyInjection;
using Mocha.Sagas;
using Mocha.Transport.InMemory;

namespace Mocha.Testing;

public sealed class InMemoryTestHost : IAsyncDisposable
{
    private readonly ServiceProvider _provider;
    private readonly IAsyncDisposable _running;
    private readonly TimeProvider _time;

    private InMemoryTestHost(
        ServiceProvider provider,
        IAsyncDisposable running,
        MessageTracker tracker)
    {
        _provider = provider;
        _running = running;
        _time = provider.GetService<TimeProvider>() ?? TimeProvider.System;
        Tracker = tracker;
    }

    public MessageTracker Tracker { get; }

    public IServiceProvider Services => _provider;

    public static async Task<InMemoryTestHost> StartAsync(
        Action<IMessageBusHostBuilder> configure,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var tracker = new MessageTracker();
        var services = new ServiceCollection();
        var builder = services.AddMessageBus().AddInMemory().AddMessageTracking(tracker);
        configure(builder);
        services.AddInMemorySagas();
        var provider = services.BuildServiceProvider(validateScopes: true);
        try
        {
            var running = await provider.StartMessageBusAsync(cancellationToken)
                .ConfigureAwait(false);
            return new(provider, running, tracker);
        }
        catch
        {
            await provider.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public Task<TestRun> RunAsync(
        Func<IMessageBus, ValueTask> action,
        CancellationToken cancellationToken = default)
        => RunAsync(action, TestRunOptions.Default, cancellationToken);

    public Task<TestRun> RunAsync(
        Func<IMessageBus, ValueTask> action,
        TestRunOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        return RunAsync((bus, _) => action(bus), options, cancellationToken);
    }

    public Task<TestRun> RunAsync(
        Func<IMessageBus, CancellationToken, ValueTask> action,
        CancellationToken cancellationToken = default)
        => RunAsync(action, TestRunOptions.Default, cancellationToken);

    public Task<TestRun> RunAsync(
        Func<IMessageBus, CancellationToken, ValueTask> action,
        TestRunOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(options);
        return Tracker.RunAsync(
            async token =>
            {
                var scope = _provider.CreateAsyncScope();
                await using var lifetime = scope.ConfigureAwait(false);
                var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
                await action(bus, token).ConfigureAwait(false);
            },
            options.TimeProvider is null ? options with { TimeProvider = _time } : options,
            cancellationToken);
    }

    public void ShouldHaveNoWorkOutsideRuns() => Tracker.ShouldHaveNoWorkOutsideRuns();

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _running.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            await _provider.DisposeAsync().ConfigureAwait(false);
        }
    }
}
