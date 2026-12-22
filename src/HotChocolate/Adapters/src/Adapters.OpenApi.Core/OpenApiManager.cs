using System.Collections.Concurrent;
using System.Collections.Immutable;
using HotChocolate.Adapters.OpenApi.Configuration;
using HotChocolate.AspNetCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace HotChocolate.Adapters.OpenApi;

internal sealed class OpenApiManager : IDisposable
{
    private readonly IOptionsMonitor<OpenApiSetup> _setupMonitor;
    private readonly IServiceProvider _applicationServices;
    private readonly ConcurrentDictionary<string, Lazy<OpenApiRegistration>> _registrations = new();
    private readonly Lock _stopLock = new();
    private readonly List<OpenApiDefinitionRegistry> _runningRegistries = [];
    private bool _disposed;
    private bool _stopped;

    public OpenApiManager(
        IOptionsMonitor<OpenApiSetup> setupMonitor,
        IServiceProvider applicationServices)
    {
        ArgumentNullException.ThrowIfNull(setupMonitor);
        ArgumentNullException.ThrowIfNull(applicationServices);
        _setupMonitor = setupMonitor;
        _applicationServices = applicationServices;
    }

    public ImmutableArray<string> Names
        => _applicationServices
            .GetServices<IConfigureOptions<OpenApiSetup>>()
            .OfType<ConfigureNamedOptions<OpenApiSetup>>()
            .Select(c => c.Name)
            .Where(n => !string.IsNullOrEmpty(n))
            .Distinct()
            .ToImmutableArray()!;

    public OpenApiSetup GetSetup(string? name = null)
    {
        name ??= ISchemaDefinition.DefaultName;
        return _setupMonitor.Get(name);
    }

    public OpenApiRegistration Get(string? name = null)
    {
        name ??= ISchemaDefinition.DefaultName;
        return _registrations
            .GetOrAdd(
                name,
                static (key, manager) =>
                    new Lazy<OpenApiRegistration>(
                        () => manager.CreateRegistration(key),
                        LazyThreadSafetyMode.ExecutionAndPublication),
                this)
            .Value;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        OpenApiDefinitionRegistry[] runningRegistries;

        lock (_stopLock)
        {
            if (_stopped)
            {
                return;
            }

            _stopped = true;
            runningRegistries = [.. _runningRegistries];
            _runningRegistries.Clear();
        }

        foreach (var registry in runningRegistries)
        {
            registry.Stop();
        }

        var updates = runningRegistries.Select(
            registry => registry.WaitForUpdateAsync(cancellationToken));

        await Task.WhenAll(updates).ConfigureAwait(false);
    }

    private OpenApiRegistration CreateRegistration(string name)
    {
        var setup = _setupMonitor.Get(name);

        var storageFactory =
            setup.StorageFactory
            ?? throw new InvalidOperationException(
                $"No {nameof(IOpenApiDefinitionStorage)} is registered for schema '{name}'. "
                    + "Call 'AddOpenApiDefinitionStorage(...)' when configuring the GraphQL server.");

        var storage = storageFactory(_applicationServices);
        var endpointDataSource = _applicationServices.GetRequiredService<IDynamicEndpointDataSource>();
        var documentTransformer = _applicationServices.GetRequiredService<IDynamicOpenApiDocumentTransformer>();
        var registry = new OpenApiDefinitionRegistry(storage, documentTransformer, endpointDataSource);
        bool stopped;

        lock (_stopLock)
        {
            stopped = _stopped;

            if (!stopped)
            {
                _runningRegistries.Add(registry);
            }
        }

        if (stopped)
        {
            registry.Stop();
        }
        else
        {
            registry.Start();
        }

        var executorProxy = HttpRequestExecutorProxy.Create(_applicationServices, name);

        return new OpenApiRegistration(registry, executorProxy, endpointDataSource, documentTransformer);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        foreach (var lazyRegistration in _registrations.Values)
        {
            if (!lazyRegistration.IsValueCreated)
            {
                continue;
            }

            var registration = lazyRegistration.Value;

            registration.Registry.Dispose();
            registration.ExecutorProxy.Dispose();
        }

        _registrations.Clear();
    }
}
