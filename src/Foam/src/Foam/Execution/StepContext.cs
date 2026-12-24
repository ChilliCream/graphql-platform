using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Foam;

/// <summary>
/// Services, scoped resources and cancellation for one execution. The runtime creates it; the default value runs on
/// <see cref="StepRuntime.Default"/> without services.
/// </summary>
public readonly struct StepContext
{
    private static readonly object s_cleanupToken = CancellationToken.None;
    private StepRuntime? BoundRuntime { get; init; }

    internal StepContext(StepRuntime runtime, IServiceProvider? services, CancellationToken cancellationToken)
    {
        BoundRuntime = runtime;
        Services = services;
        Token = cancellationToken;
    }

    /// <summary>
    /// The application services for this invocation.
    /// </summary>
    public IServiceProvider? Services { get; }

    /// <summary>
    /// The cancellation token for the current operation. Cleanup uses a non-cancellable token.
    /// </summary>
    public CancellationToken CancellationToken => Token;

    /// <summary>
    /// The runtime that executes this context's steps.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public StepRuntime Runtime => BoundRuntime ?? StepRuntime.Default;

    internal StepContext WithRuntime(StepRuntime runtime)
        => ReferenceEquals(Runtime, runtime) ? this : this with { BoundRuntime = runtime };

    private CancellationToken Token { get; init; }

    private Resource? Resources { get; init; }

    internal bool IsCancellationDeferred { get; private init; }

    /// <summary>
    /// Runs a child with the current scope and cancellation token. In the function of a replacement, the replaced step
    /// runs itself.
    /// </summary>
    /// <exception cref="OperationCanceledException">
    /// The current token is already canceled.
    /// </exception>
    [StackTraceHidden]
    public ValueTask<Result<T>> InvokeAsync<T>(IStep<T> step)
    {
        CancellationToken.ThrowIfCancellationRequested();

        var runtime = Runtime;
        var handler = runtime.Handlers?.Find<T, IStep<T>>(
            step,
            caller: null,
            number: 0,
            location: null,
            runtime.RunsOriginal(step));
        return handler is not null
            ? handler(new(step, this) { RunsPlan = true, IsAdmitted = true })
            : runtime.ExecutePlanAsync<T, IStep<T>>(step.Plan, step, this, admitted: false);
    }

    /// <summary>
    /// Runs a step that compiled code calls, or what the runtime runs instead of it.
    /// </summary>
    /// <param name="step">The called step.</param>
    /// <param name="caller">The composition that makes the call.</param>
    /// <param name="call">
    /// The number of the call among the calls of this step in the composition, starting at 1, or 0 when it is unknown.
    /// </param>
    /// <exception cref="OperationCanceledException">
    /// The current token is already canceled.
    /// </exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [StackTraceHidden]
    public ValueTask<Result<T>> CallAsync<T, TStep>(TStep step, Type caller, int call) where TStep : IStep<T>
    {
        CancellationToken.ThrowIfCancellationRequested();

        return Runtime.Handlers?.Find<T, TStep>(step, caller, call) is { } handler
                ? StepHandlers.RunAsync(handler, step, this)
            : typeof(TStep).IsAbstract ? StepRuntime.RunEntryAsync(step.Plan, step, this) : step.RunAsync(this);
    }

    /// <summary>
    /// Resolves a required service from the application service provider.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The provider is absent or supplies no service of the requested type.
    /// </exception>
    public T Get<T>()
        => Services?.GetService(typeof(T)) is T service ? service : throw ThrowHelper.MissingService(typeof(T));

    /// <summary>
    /// Resolves a required service for a generated step, reporting its declaration on failure.
    /// </summary>
    /// <typeparam name="T">The required service type.</typeparam>
    /// <typeparam name="TStep">The generated step type.</typeparam>
    /// <param name="location">The declaration in file(line,column) form, or null when unavailable.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T Get<T, TStep>(string? location)
        => Services?.GetService(typeof(T)) is T service
            ? service
            : throw ThrowHelper.MissingService(typeof(T), typeof(TStep), location);

    /// <summary>
    /// Resolves the innermost resource of the requested type, using the underlying type for a nullable value type.
    /// During cleanup, a provided cancellation token is non-cancellable.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// No enclosing scope provides the resource.
    /// </exception>
    public T GetScoped<T>()
        => FindResource(typeof(T)) is { } value ? (T)value : throw ThrowHelper.MissingScope(typeof(T));

    /// <summary>
    /// Resolves a required scoped resource for a generated step, reporting its declaration on failure.
    /// </summary>
    /// <typeparam name="T">The required scoped resource type.</typeparam>
    /// <typeparam name="TStep">The generated step type.</typeparam>
    /// <param name="location">The declaration in file(line,column) form, or null when unavailable.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T GetScoped<T, TStep>(string? location)
        => FindResource(typeof(T)) is { } value
            ? (T)value
            : throw ThrowHelper.MissingScope(typeof(T), typeof(TStep), location);

    /// <summary>
    /// Resolves the innermost resource of the requested type, using the underlying type for a nullable value type.
    /// During cleanup, a provided cancellation token is non-cancellable.
    /// </summary>
    /// <returns>
    /// The resource, or the default value of the requested type if no enclosing scope provides it.
    /// </returns>
    public T? FindScoped<T>() => FindResource(typeof(T)) is { } value ? (T)value : default;

    internal StepContext WithResource<T>(T value) where T : notnull
    {
        var resource = new Resource(typeof(T), value, Resources);
        var token =
            !IsCancellationDeferred && typeof(T) == typeof(CancellationToken)
                ? (CancellationToken)resource.Value
                : Token;
        return this with { Resources = resource, Token = token };
    }

    /// <summary>
    /// Returns the context of the body of a compiled Provide.
    /// </summary>
    /// <param name="resource">The provided resource.</param>
    /// <param name="site">Returns the plan node, for the diagnostic of an absent resource.</param>
    /// <exception cref="ArgumentNullException">The resource is null.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public StepContext ProvideResource<T>(T? resource, Func<PlanNode> site)
        where T : notnull
        => WithResource(resource ?? throw ThrowHelper.NullScopeResource(site(), typeof(T)));

    /// <summary>
    /// Whether the body of a Provide ended because the token that it provides was canceled.
    /// </summary>
    /// <param name="exception">What the body threw.</param>
    /// <param name="outer">The context outside of the Provide.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool IsOwnCancellation(OperationCanceledException exception, StepContext outer)
        => CancellationToken != outer.CancellationToken
        && CancellationToken.IsCancellationRequested
        && exception.CancellationToken == CancellationToken;

    /// <summary>
    /// Returns the context of a cleanup, which runs even when the caller has canceled.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public StepContext DeferCancellation()
        => this with { IsCancellationDeferred = true, Token = CancellationToken.None };

    private object? FindResource(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        for (var current = Resources; current is not null; current = current.Parent)
        {
            if (type == current.Type)
            {
                return IsCancellationDeferred && type == typeof(CancellationToken) ? s_cleanupToken : current.Value;
            }
        }

        return null;
    }

    private sealed record Resource(Type Type, object Value, Resource? Parent);
}
