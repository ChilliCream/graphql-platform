using GreenDonut;
using GreenDonut.DependencyInjection;
using HotChocolate.Properties;

namespace HotChocolate.Fetching;

internal sealed class ExecutionDataLoaderScope(
    IServiceProvider serviceProvider,
    IBatchScheduler batchScheduler,
    IReadOnlyDictionary<Type, DataLoaderRegistration> registrations)
    : IDataLoaderScope
{
#if NET9_0_OR_GREATER
    private readonly Lock _sync = new();
#else
    private readonly object _sync = new();
#endif
    private Dictionary<string, IDataLoader>? _dataLoaders;

    private readonly IServiceProvider _serviceProvider = new DataLoaderServiceProvider(serviceProvider, batchScheduler);

    public T GetDataLoader<T>(DataLoaderFactory<T> createDataLoader, string? name = null) where T : IDataLoader
    {
        name ??= CreateKey<T>();

        var dataLoader = GetOrAddDataLoader(name, createDataLoader);

        if (dataLoader is T typed)
        {
            return typed;
        }

        throw new RegisterDataLoaderException(
            string.Format(
                FetchingResources.DefaultDataLoaderRegistry_GetOrRegister,
                name,
                typeof(T).FullName));
    }

    public T GetDataLoader<T>() where T : IDataLoader
        => (T)GetOrAddDataLoader<T>(CreateKey<T>(), createDataLoader: null);

    private IDataLoader GetOrAddDataLoader<T>(string key, DataLoaderFactory<T>? createDataLoader)
        where T : IDataLoader
    {
        lock (_sync)
        {
            if (_dataLoaders is not null && _dataLoaders.TryGetValue(key, out var existing))
            {
                return existing;
            }
        }

        var created = createDataLoader is null
            ? CreateDataLoader<T>()
            : createDataLoader(_serviceProvider);

        lock (_sync)
        {
            _dataLoaders ??= [];

            if (_dataLoaders.TryAdd(key, created))
            {
                return created;
            }

            return _dataLoaders[key];
        }
    }

    private T CreateDataLoader<T>() where T : IDataLoader
    {
        if (registrations.TryGetValue(typeof(T), out var registration))
        {
            return (T)registration.CreateDataLoader(_serviceProvider);
        }

        var adHocRegistration = new DataLoaderRegistration(typeof(T));
        return (T)adHocRegistration.CreateDataLoader(_serviceProvider);
    }

    private static string CreateKey<T>()
        => typeof(T).FullName ?? typeof(T).Name;

    private sealed class DataLoaderServiceProvider : IServiceProvider, IKeyedServiceProvider
    {
        private readonly IServiceProvider _innerServiceProvider;
        private readonly IServiceProviderIsService? _serviceInspector;
        private readonly IServiceProviderIsKeyedService? _keyedServiceInspector;
        private readonly IBatchScheduler _batchScheduler;

        public DataLoaderServiceProvider(IServiceProvider innerServiceProvider, IBatchScheduler batchScheduler)
        {
            _innerServiceProvider = innerServiceProvider;
            _batchScheduler = batchScheduler;

            var keyedServiceInspector = innerServiceProvider.GetService<IServiceProviderIsKeyedService>();
            if (keyedServiceInspector is not null)
            {
                var serviceInspector = new CombinedServiceProviderIsKeyedService(keyedServiceInspector);
                _serviceInspector = serviceInspector;
                _keyedServiceInspector = serviceInspector;
            }
            else
            {
                var serviceInspector = innerServiceProvider.GetService<IServiceProviderIsService>();
                _serviceInspector = serviceInspector is not null
                    ? new CombinedServiceProviderIsService(serviceInspector)
                    : null;
            }
        }

        public object? GetService(Type serviceType)
        {
            ArgumentNullException.ThrowIfNull(serviceType);

            if (serviceType == typeof(IServiceProviderIsService))
            {
                return _serviceInspector;
            }

            if (serviceType == typeof(IServiceProviderIsKeyedService))
            {
                return _keyedServiceInspector;
            }

            if (serviceType == typeof(IBatchScheduler))
            {
                return _batchScheduler;
            }

            return _innerServiceProvider.GetService(serviceType);
        }

        public object? GetKeyedService(Type serviceType, object? serviceKey)
        {
            ArgumentNullException.ThrowIfNull(serviceType);

            return _innerServiceProvider is IKeyedServiceProvider keyedServiceProvider
                ? keyedServiceProvider.GetKeyedService(serviceType, serviceKey)
                : null;
        }

        public object GetRequiredKeyedService(Type serviceType, object? serviceKey)
        {
            ArgumentNullException.ThrowIfNull(serviceType);

            return _innerServiceProvider.GetRequiredKeyedService(serviceType, serviceKey);
        }

        private sealed class CombinedServiceProviderIsService(
            IServiceProviderIsService innerIsServiceInspector)
            : IServiceProviderIsService
        {
            public bool IsService(Type serviceType)
                => typeof(IBatchDispatcher) == serviceType
                    || innerIsServiceInspector.IsService(serviceType);
        }

        private sealed class CombinedServiceProviderIsKeyedService(
            IServiceProviderIsKeyedService innerIsKeyedServiceInspector)
            : IServiceProviderIsKeyedService
        {
            public bool IsService(Type serviceType)
                => typeof(IBatchDispatcher) == serviceType
                    || innerIsKeyedServiceInspector.IsService(serviceType);

            public bool IsKeyedService(Type serviceType, object? serviceKey)
                => innerIsKeyedServiceInspector.IsKeyedService(serviceType, serviceKey);
        }
    }
}
