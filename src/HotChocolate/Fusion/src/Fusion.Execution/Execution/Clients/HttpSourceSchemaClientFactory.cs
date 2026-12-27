using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Clients.AliasBatching;
using HotChocolate.Fusion.Transport.Http;
using HotChocolate.Fusion.Types;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;

namespace HotChocolate.Fusion.Execution.Clients;

internal sealed class HttpSourceSchemaClientFactory
    : SourceSchemaClientFactory<HttpSourceSchemaClientConfiguration>
    , ISharedSourceSchemaClientFactory
    , IDisposable
{
    private static readonly TimeSpan s_maxClientAge = TimeSpan.FromMinutes(2);
    private readonly Lock _sync = new();
    private readonly ConditionalWeakTable<HttpSourceSchemaClientConfiguration, SharedClientEntry> _sharedClients = [];
    private readonly ConditionalWeakTable<HttpSourceSchemaClientConfiguration, AliasBatchQueryCache> _aliasBatchQueryCaches = [];
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IOptionsMonitor<HttpClientFactoryOptions>? _httpClientFactoryOptions;
    private readonly IDisposable? _optionsChangeRegistration;
    private readonly bool _isDefaultHttpClientFactory;
    private readonly TimeProvider _timeProvider;

    public HttpSourceSchemaClientFactory(
        IHttpClientFactory httpClientFactory,
        IOptionsMonitor<HttpClientFactoryOptions>? httpClientFactoryOptions,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _httpClientFactory = httpClientFactory;
        _httpClientFactoryOptions = httpClientFactoryOptions;
        _timeProvider = timeProvider;
        _isDefaultHttpClientFactory =
            httpClientFactory.GetType().FullName == "Microsoft.Extensions.Http.DefaultHttpClientFactory";
        _optionsChangeRegistration = httpClientFactoryOptions?.OnChange((_, _) => InvalidateSharedClients());
    }

    protected override ISourceSchemaClient CreateClient(
        FusionSchemaDefinition schema,
        HttpSourceSchemaClientConfiguration configuration)
    {
        var httpClient = _httpClientFactory.CreateClient(configuration.HttpClientName);
        httpClient.BaseAddress = configuration.BaseAddress;

        return new HttpSourceSchemaClient(
            GraphQLHttpClient.Create(httpClient, disposeHttpClient: true),
            configuration,
            schema.GetRequestOptions().AnnotateOperationKind,
            GetAliasBatchQueryCache(configuration),
            _timeProvider);
    }

    /// <summary>
    /// Gets the cache that the clients of <paramref name="configuration"/> share, or
    /// <see langword="null"/> when its clients never send alias-batched requests.
    /// </summary>
    internal AliasBatchQueryCache? GetAliasBatchQueryCache(HttpSourceSchemaClientConfiguration configuration)
    {
        var capabilities = configuration.Capabilities;

        // Variable batching and request batching take precedence over alias batching,
        // so a source schema that supports both never receives an alias-batched request.
        if (!capabilities.HasFlag(SourceSchemaClientCapabilities.AliasBatching)
            || (capabilities.HasFlag(SourceSchemaClientCapabilities.VariableBatching)
                && capabilities.HasFlag(SourceSchemaClientCapabilities.RequestBatching)))
        {
            return null;
        }

        return _aliasBatchQueryCaches.GetValue(configuration, static _ => new AliasBatchQueryCache());
    }

    public bool TryGetSharedClient(
        FusionSchemaDefinition schema,
        ISourceSchemaClientConfiguration configuration,
        [NotNullWhen(true)] out SharedSourceSchemaClient? client)
    {
        // Only clients of the default IHttpClientFactory are shared.
        if (!_isDefaultHttpClientFactory
            || _httpClientFactoryOptions is null
            || configuration is not HttpSourceSchemaClientConfiguration httpConfiguration)
        {
            client = null;
            return false;
        }

        var annotateOperationKind = schema.GetRequestOptions().AnnotateOperationKind;
        var now = Stopwatch.GetTimestamp();

        if (!_sharedClients.TryGetValue(httpConfiguration, out var entry)
            || !entry.CanServe(annotateOperationKind, now))
        {
            lock (_sync)
            {
                if (!_sharedClients.TryGetValue(httpConfiguration, out entry)
                    || !entry.CanServe(annotateOperationKind, now))
                {
                    entry = CreateSharedClientEntry(schema, httpConfiguration, annotateOperationKind, now);
                    _sharedClients.AddOrUpdate(httpConfiguration, entry);
                }
            }
        }

        client = entry.Client;
        return client is not null;
    }

    private SharedClientEntry CreateSharedClientEntry(
        FusionSchemaDefinition schema,
        HttpSourceSchemaClientConfiguration configuration,
        bool annotateOperationKind,
        long now)
    {
        var maxAge = GetMaxClientAge(configuration);

        if (maxAge == TimeSpan.Zero)
        {
            return new SharedClientEntry(null, annotateOperationKind);
        }

        // The client this one replaces is never disposed, because requests that took it before it
        // expired may still be sending with it, and disposing it would cancel them. Its handler
        // belongs to the IHttpClientFactory, so the garbage collector reclaims the replaced client.
        var client = CreateSharedClient(schema, configuration);
        var expiresAt = now + (long)(maxAge.TotalSeconds * Stopwatch.Frequency);
        return new SharedClientEntry(new SharedSourceSchemaClient(client, expiresAt), annotateOperationKind);
    }

    private ISourceSchemaClient CreateSharedClient(
        FusionSchemaDefinition schema,
        HttpSourceSchemaClientConfiguration configuration)
    {
        if (_httpClientFactory is not IHttpMessageHandlerFactory handlerFactory)
        {
            return CreateClient(schema, configuration);
        }

        // A shared client has no HttpClient configuration callbacks, so this is the client that the
        // IHttpClientFactory creates.
        var handler = handlerFactory.CreateHandler(configuration.HttpClientName);
        var httpClient = new HttpClient(handler, disposeHandler: false) { BaseAddress = configuration.BaseAddress };

        return new HttpSourceSchemaClient(
            new DefaultGraphQLHttpClient(httpClient, handler),
            configuration,
            schema.GetRequestOptions().AnnotateOperationKind,
            GetAliasBatchQueryCache(configuration),
            _timeProvider);
    }

    private void InvalidateSharedClients()
    {
        // Named HttpClient options decide whether and how long clients are shared.
        lock (_sync)
        {
            IEnumerable<KeyValuePair<HttpSourceSchemaClientConfiguration, SharedClientEntry>> entries = _sharedClients;

            foreach (var (_, entry) in entries)
            {
                entry.Client?.Invalidate();
            }

            _sharedClients.Clear();
        }
    }

    internal TimeSpan GetMaxClientAge(HttpSourceSchemaClientConfiguration configuration)
    {
        var options = _httpClientFactoryOptions!.Get(configuration.HttpClientName);

        // Clients with HttpClient configuration callbacks are created per request.
        if (options.HttpClientActions.Count > 0)
        {
            return TimeSpan.Zero;
        }

        var handlerLifetime = options.HandlerLifetime;

        // A shared client is replaced after the handler lifetime, at most after 2 minutes.
        if (handlerLifetime == Timeout.InfiniteTimeSpan || handlerLifetime > s_maxClientAge)
        {
            return s_maxClientAge;
        }

        return handlerLifetime;
    }

    public void Dispose() => _optionsChangeRegistration?.Dispose();

    private sealed record SharedClientEntry(SharedSourceSchemaClient? Client, bool AnnotateOperationKind)
    {
        public bool CanServe(bool annotateOperationKind, long now)
            => AnnotateOperationKind == annotateOperationKind && (Client is null || Client.IsValid(now));
    }
}
