using System.Diagnostics;
using HotChocolate.Language;
using HotChocolate.PersistedOperations;

namespace HotChocolate.Execution.Options;

/// <summary>
/// Represents the entirety of settings to configure the behavior of the
/// query execution engine.
/// </summary>
public class RequestExecutorOptions : IRequestExecutorOptionsAccessor
{
    internal const int DefaultMaxAllowedConditions = 1024;
    internal const int DefaultMaxAllowedRepeatedVariableNodes = 100_000;
    private static readonly TimeSpan s_minExecutionTimeout = TimeSpan.FromMilliseconds(100);
    private TimeSpan _executionTimeout;

    /// <summary>
    /// <para>Initializes a new instance of <see cref="RequestExecutorOptions"/>.</para>
    /// <para>
    /// If the debugger is attached (<see cref="Debugger.IsAttached"/>) new instances will be
    /// initialized with a default <see cref="ExecutionTimeout"/> of 30 minutes; otherwise, the
    /// default <see cref="ExecutionTimeout"/> will be 30 seconds.
    /// </para>
    /// </summary>
    public RequestExecutorOptions()
    {
        _executionTimeout = Debugger.IsAttached
            ? TimeSpan.FromMinutes(30)
            : TimeSpan.FromSeconds(30);
    }

    /// <summary>
    /// Gets or sets maximum allowed execution time of a query.
    /// The minimum allowed value is <c>100</c> milliseconds.
    /// </summary>
    public TimeSpan ExecutionTimeout
    {
        get => _executionTimeout;
        set
        {
            _executionTimeout = value < s_minExecutionTimeout
                ? s_minExecutionTimeout
                : value;
        }
    }

    /// <summary>
    /// Gets or sets whether exception details should be included for GraphQL
    /// errors in the GraphQL response.
    /// <see cref="Debugger.IsAttached"/> by default.
    /// </summary>
    /// <remarks>
    /// When set to <c>true</c> includes the message and stack trace of exceptions
    /// in the user-facing GraphQL error.
    /// Since this could leak security-critical information, this option should only
    /// be set to <c>true</c> for development purposes and not in production environments.
    /// </remarks>
    public bool IncludeExceptionDetails { get; set; } = Debugger.IsAttached;

    /// <summary>
    /// Gets or sets the maximum number of value nodes that repeated references to variables
    /// whose values are lists or objects may add to one argument value. Exceeding it produces
    /// a GraphQL field error.
    /// <c>100,000</c> by default.
    /// </summary>
    public int MaxAllowedRepeatedVariableNodes { get; set; }
        = DefaultMaxAllowedRepeatedVariableNodes;

    /// <summary>
    /// Specifies the behavior of the persisted operation pipeline.
    /// </summary>
    public PersistedOperationOptions PersistedOperations
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value, nameof(PersistedOperationOptions));
            field = value;
        }
    } = new();

    /// <summary>
    /// Gets or sets the default error handling mode for null propagation.
    /// <see cref="ErrorHandlingMode.Propagate"/> by default.
    /// </summary>
    public ErrorHandlingMode DefaultErrorHandlingMode { get; set; } = ErrorHandlingMode.Propagate;

    /// <summary>
    /// Gets or sets whether the <see cref="DefaultErrorHandlingMode"/> can be overridden
    /// on a per-request basis.
    /// <c>false</c> by default.
    /// </summary>
    public bool AllowErrorHandlingModeOverride { get; set; }

    /// <summary>
    /// Gets or sets the maximum number of distinct <c>@skip</c>/<c>@include</c>
    /// conditions an operation may declare. Exceeding it produces a GraphQL
    /// request error at operation compile time.
    /// <c>1024</c> by default.
    /// </summary>
    public int MaxAllowedIncludeConditions { get; set; } = DefaultMaxAllowedConditions;

    /// <summary>
    /// Gets or sets the maximum number of distinct <c>@defer</c> conditions
    /// an operation may declare. Exceeding it produces a GraphQL
    /// request error at operation compile time.
    /// <c>1024</c> by default.
    /// </summary>
    public int MaxAllowedDeferConditions { get; set; } = DefaultMaxAllowedConditions;
}
