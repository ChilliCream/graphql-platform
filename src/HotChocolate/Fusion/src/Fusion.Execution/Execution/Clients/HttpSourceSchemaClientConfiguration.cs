using System.Collections.Immutable;
using System.Net.Http.Headers;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Transport;
using HotChocolate.Fusion.Transport.Http;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Execution.Clients;

/// <summary>
/// Represents the configuration for fetching data from a source schema over HTTP.
/// </summary>
public class HttpSourceSchemaClientConfiguration : ISourceSchemaClientConfiguration
{
    public const string DefaultClientName = "fusion";

    /// <summary>
    /// The default maximum time to wait for data on a subscription response stream.
    /// </summary>
    public static readonly TimeSpan DefaultSubscriptionReadTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Initializes a new instance of <see cref="HttpSourceSchemaClientConfiguration"/>.
    /// </summary>
    /// <param name="name">
    /// The name of the source schema.
    /// </param>
    /// <param name="baseAddress">
    /// The base address of the source schema.
    /// </param>
    /// <param name="supportedOperations">
    /// The supported operations.
    /// </param>
    /// <param name="capabilities">
    /// The client capabilities.
    /// </param>
    /// <param name="onError">
    /// The error handling mode requested by the source schema.
    /// </param>
    /// <param name="subscriptionReadTimeout">
    /// The maximum time to wait for data on a subscription response stream. Keep-alive messages count
    /// as data. <c>null</c> uses <see cref="DefaultSubscriptionReadTimeout"/>,
    /// <see cref="Timeout.InfiniteTimeSpan"/> disables the timeout. A finite value must be between
    /// one millisecond and <c>uint.MaxValue - 1</c> milliseconds.
    /// </param>
    /// <param name="defaultAcceptHeaderValues">
    /// The <c>Accept</c> header values sent in case of a single, non-Subscription GraphQL request.
    /// </param>
    /// <param name="batchingAcceptHeaderValues">
    /// The <c>Accept</c> header values sent in case of a batching request.
    /// </param>
    /// <param name="subscriptionAcceptHeaderValues">
    /// The <c>Accept</c> header values sent in case of a subscription. The header always ends with
    /// <c>application/graphql-response+json</c> at the lowest quality of the values, unless the
    /// values name it.
    /// </param>
    /// <param name="onBeforeSend">
    /// The action to call before the request is sent.
    /// </param>
    /// <param name="onAfterReceive">
    /// The action to call after the response is received.
    /// </param>
    /// <param name="onSourceSchemaResult">
    /// The action to call after a <see cref="SourceSchemaResult"/> was materialized.
    /// </param>
    public HttpSourceSchemaClientConfiguration(
        string name,
        Uri baseAddress,
        SupportedOperationType supportedOperations = SupportedOperationType.All,
        SourceSchemaClientCapabilities capabilities = SourceSchemaClientCapabilities.Default,
        ErrorHandlingMode? onError = null,
        TimeSpan? subscriptionReadTimeout = null,
        ImmutableArray<MediaTypeWithQualityHeaderValue>? defaultAcceptHeaderValues = null,
        ImmutableArray<MediaTypeWithQualityHeaderValue>? batchingAcceptHeaderValues = null,
        ImmutableArray<MediaTypeWithQualityHeaderValue>? subscriptionAcceptHeaderValues = null,
        Action<OperationPlanContext, ExecutionNode, HttpRequestMessage>? onBeforeSend = null,
        Action<OperationPlanContext, ExecutionNode, HttpResponseMessage>? onAfterReceive = null,
        Action<OperationPlanContext, ExecutionNode, SourceSchemaResult>? onSourceSchemaResult = null)
        : this(
            name,
            DefaultClientName,
            baseAddress,
            supportedOperations,
            capabilities,
            onError,
            subscriptionReadTimeout,
            defaultAcceptHeaderValues,
            batchingAcceptHeaderValues,
            subscriptionAcceptHeaderValues,
            onBeforeSend,
            onAfterReceive,
            onSourceSchemaResult)
    {
    }

    /// <summary>
    /// Initializes a new instance of <see cref="HttpSourceSchemaClientConfiguration"/>.
    /// </summary>
    /// <param name="name">
    /// The name of the source schema.
    /// </param>
    /// <param name="httpClientName">
    /// The name of the http client.
    /// </param>
    /// <param name="baseAddress">
    /// The base address of the source schema.
    /// </param>
    /// <param name="supportedOperations">
    /// The supported operations.
    /// </param>
    /// <param name="capabilities">
    /// The client capabilities.
    /// </param>
    /// <param name="onError">
    /// The error handling mode requested by the source schema.
    /// </param>
    /// <param name="subscriptionReadTimeout">
    /// The maximum time to wait for data on a subscription response stream. Keep-alive messages count
    /// as data. <c>null</c> uses <see cref="DefaultSubscriptionReadTimeout"/>,
    /// <see cref="Timeout.InfiniteTimeSpan"/> disables the timeout. A finite value must be between
    /// one millisecond and <c>uint.MaxValue - 1</c> milliseconds.
    /// </param>
    /// <param name="defaultAcceptHeaderValues">
    /// The <c>Accept</c> header values sent in case of a single, non-Subscription GraphQL request.
    /// </param>
    /// <param name="batchingAcceptHeaderValues">
    /// The <c>Accept</c> header values sent in case of a batching request.
    /// </param>
    /// <param name="subscriptionAcceptHeaderValues">
    /// The <c>Accept</c> header values sent in case of a subscription. The header always ends with
    /// <c>application/graphql-response+json</c>, unless the values name it.
    /// </param>
    /// <param name="onBeforeSend">
    /// The action to call before the request is sent.
    /// </param>
    /// <param name="onAfterReceive">
    /// The action to call after the response is received.
    /// </param>
    /// <param name="onSourceSchemaResult">
    /// The action to call after a <see cref="SourceSchemaResult"/> was materialized.
    /// </param>
    public HttpSourceSchemaClientConfiguration(
        string name,
        string httpClientName,
        Uri baseAddress,
        SupportedOperationType supportedOperations = SupportedOperationType.All,
        SourceSchemaClientCapabilities capabilities = SourceSchemaClientCapabilities.Default,
        ErrorHandlingMode? onError = null,
        TimeSpan? subscriptionReadTimeout = null,
        ImmutableArray<MediaTypeWithQualityHeaderValue>? defaultAcceptHeaderValues = null,
        ImmutableArray<MediaTypeWithQualityHeaderValue>? batchingAcceptHeaderValues = null,
        ImmutableArray<MediaTypeWithQualityHeaderValue>? subscriptionAcceptHeaderValues = null,
        Action<OperationPlanContext, ExecutionNode, HttpRequestMessage>? onBeforeSend = null,
        Action<OperationPlanContext, ExecutionNode, HttpResponseMessage>? onAfterReceive = null,
        Action<OperationPlanContext, ExecutionNode, SourceSchemaResult>? onSourceSchemaResult = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(httpClientName);
        ArgumentNullException.ThrowIfNull(baseAddress);

        if (subscriptionReadTimeout is { } readTimeout
            && readTimeout != Timeout.InfiniteTimeSpan
            && !ReadTimeoutStream.IsValidTimeout(readTimeout))
        {
            throw new ArgumentOutOfRangeException(
                nameof(subscriptionReadTimeout),
                readTimeout,
                "The subscription read timeout must be Timeout.InfiniteTimeSpan or between 1 millisecond "
                + "and uint.MaxValue - 1 milliseconds.");
        }

        Name = name;
        HttpClientName = httpClientName;
        BaseAddress = baseAddress;
        SupportedOperations = supportedOperations;
        Capabilities = capabilities;
        OnError = onError;

        DefaultAcceptHeaderValue = defaultAcceptHeaderValues is null
            ? AcceptContentTypes.DefaultHeader
            : AcceptContentTypes.FormatAcceptHeader(defaultAcceptHeaderValues.Value);

        BatchingAcceptHeaderValue = batchingAcceptHeaderValues is null
            ? AcceptContentTypes.BatchingHeader
            : AcceptContentTypes.FormatAcceptHeader(batchingAcceptHeaderValues.Value);

        SubscriptionAcceptHeaderValue = subscriptionAcceptHeaderValues is null
            ? AcceptContentTypes.SubscriptionHeader
            : AcceptContentTypes.FormatSubscriptionAcceptHeader(
                subscriptionAcceptHeaderValues.Value);

        OnBeforeSend = onBeforeSend;
        OnAfterReceive = onAfterReceive;
        OnSourceSchemaResult = onSourceSchemaResult;
        SubscriptionReadTimeout = subscriptionReadTimeout ?? DefaultSubscriptionReadTimeout;
    }

    /// <summary>
    /// Gets the name of the source schema.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the name of the underlying http client.
    /// </summary>
    public string HttpClientName { get; }

    /// <summary>
    /// Gets the base address of the source schema.
    /// </summary>
    public Uri BaseAddress { get; }

    /// <summary>
    /// Gets the supported operations.
    /// </summary>
    public SupportedOperationType SupportedOperations { get; }

    /// <summary>
    /// Gets the client capabilities.
    /// </summary>
    public SourceSchemaClientCapabilities Capabilities { get; }

    /// <summary>
    /// Gets the error handling mode requested by the source schema.
    /// </summary>
    public ErrorHandlingMode? OnError { get; }

    /// <summary>
    /// Gets a pre-formatted Accept header string for single, non-Subscription GraphQL requests.
    /// </summary>
    public string DefaultAcceptHeaderValue { get; }

    /// <summary>
    /// Gets a pre-formatted Accept header string for batching requests.
    /// </summary>
    public string BatchingAcceptHeaderValue { get; }

    /// <summary>
    /// Gets a pre-formatted Accept header string for subscriptions, which always includes
    /// <c>application/graphql-response+json</c>.
    /// </summary>
    public string SubscriptionAcceptHeaderValue { get; }

    /// <summary>
    /// Called before the request is sent.
    /// </summary>
    public Action<OperationPlanContext, ExecutionNode, HttpRequestMessage>? OnBeforeSend { get; }

    /// <summary>
    /// Called after the response is received.
    /// </summary>
    public Action<OperationPlanContext, ExecutionNode, HttpResponseMessage>? OnAfterReceive { get; }

    /// <summary>
    /// Called after a <see cref="SourceSchemaResult"/> was materialized.
    /// </summary>
    public Action<OperationPlanContext, ExecutionNode, SourceSchemaResult>? OnSourceSchemaResult { get; }

    /// <summary>
    /// Gets the maximum time to wait for data on a subscription response stream before the source
    /// schema is considered unresponsive. Keep-alive messages count as data.
    /// <see cref="Timeout.InfiniteTimeSpan"/> disables the timeout.
    /// </summary>
    public TimeSpan SubscriptionReadTimeout { get; }

    private static class AcceptContentTypes
    {
        private static ImmutableArray<MediaTypeWithQualityHeaderValue> Default { get; } =
        [
            new("application/graphql-response+json") { CharSet = "utf-8" },
            new("application/json") { CharSet = "utf-8" },
            new("application/jsonl") { CharSet = "utf-8" },
            new("text/event-stream") { CharSet = "utf-8" }
        ];

        private static ImmutableArray<MediaTypeWithQualityHeaderValue> Batching { get; } =
        [
            new("application/jsonl") { CharSet = "utf-8" },
            new("text/event-stream") { CharSet = "utf-8" },
            new("application/graphql-response+json") { CharSet = "utf-8" },
            new("application/json") { CharSet = "utf-8" }
        ];

        private static MediaTypeWithQualityHeaderValue GraphQLResponse { get; } =
            new(ContentType.GraphQL) { CharSet = "utf-8" };

        private static ImmutableArray<MediaTypeWithQualityHeaderValue> Subscription { get; } =
        [
            new("application/jsonl") { CharSet = "utf-8" },
            new("text/event-stream") { CharSet = "utf-8" },
            GraphQLResponse
        ];

        public static string DefaultHeader { get; } = FormatAcceptHeader(Default);

        public static string BatchingHeader { get; } = FormatAcceptHeader(Batching);

        public static string SubscriptionHeader { get; } = FormatAcceptHeader(Subscription);

        public static string FormatAcceptHeader(ImmutableArray<MediaTypeWithQualityHeaderValue> values)
            => string.Join(", ", values);

        public static string FormatSubscriptionAcceptHeader(
            ImmutableArray<MediaTypeWithQualityHeaderValue> values)
        {
            foreach (var value in values)
            {
                if (string.Equals(
                    value.MediaType,
                    ContentType.GraphQL,
                    StringComparison.OrdinalIgnoreCase))
                {
                    return FormatAcceptHeader(values);
                }
            }

            var lowestQuality = 1.0;

            foreach (var value in values)
            {
                if (value.Quality is { } quality && quality < lowestQuality)
                {
                    lowestQuality = quality;
                }
            }

            if (lowestQuality >= 1.0)
            {
                return FormatAcceptHeader(values.Add(GraphQLResponse));
            }

            var lowestQualityResponse = new MediaTypeWithQualityHeaderValue(ContentType.GraphQL)
            {
                CharSet = "utf-8",
                Quality = lowestQuality
            };

            return FormatAcceptHeader(values.Add(lowestQualityResponse));
        }
    }
}
