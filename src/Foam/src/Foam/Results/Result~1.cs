using System.ComponentModel;

namespace Foam;

/// <summary>
/// A completed step. A successful value can be null.
/// </summary>
public readonly struct Result<T> : IUnobservedStep, IStep<T>, IStepResult
{
    private static readonly Plan<Result<T>, T> s_plan = new(
        PlanNode.LeafAsync<Result<T>, T>(
            static (ref step, context) => step.RunAsync(context),
            CallContract.Empty,
            [],
            isSynchronous: true));

    private readonly T? _value;
    private readonly Failure _failure;
    private readonly byte _state;

    internal Result(T value)
    {
        _value = value;
        _state = 1;
    }

    private Result(Failure failure)
    {
        if (!failure.IsInitialized)
        {
            throw ThrowHelper.Uninitialized();
        }

        _failure = failure;
        _state = 2;
    }

    internal bool IsInitialized => _state != 0;

    /// <summary>
    /// True for a successful outcome.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The result is uninitialized.
    /// </exception>
    public bool IsOk
        => _state switch
        {
            1 => true,
            2 => false,
            _ => throw ThrowHelper.Uninitialized()
        };

    /// <summary>
    /// The successful value, which can be null.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The result is a failure or is uninitialized.
    /// </exception>
    public T Value => IsOk ? _value! : throw ThrowHelper.Failed();

    /// <summary>
    /// The declared failure.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The result is a success or is uninitialized.
    /// </exception>
    public Failure Error => !IsOk ? _failure : throw ThrowHelper.Succeeded();

    /// <summary>
    /// Completes a result with a declared failure.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The failure is uninitialized.
    /// </exception>
    public static implicit operator Result<T>(Failure failure) => new(failure);

    IPlan<T> IStep<T>.Plan => s_plan;

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">
    /// The result is uninitialized.
    /// </exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ValueTask<Result<T>> RunAsync(StepContext context)
        => _state != 0 ? new(this) : throw ThrowHelper.Uninitialized();
}
