using System.Collections.Immutable;
using System.ComponentModel;

namespace Foam;

/// <summary>
/// Collects the failures of one <c>Validate</c> run. For the walk and for generated code.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public struct ValidationErrors
{
    private ImmutableArray<object>.Builder? _errors;

    /// <summary>
    /// Whether a failure was added.
    /// </summary>
    public readonly bool HasErrors => _errors is not null;

    /// <summary>
    /// Adds the error of a failure. The errors of a <see cref="ValidationFailed"/> are added one by one.
    /// </summary>
    /// <exception cref="InvalidOperationException">The failure is uninitialized.</exception>
    public void Add(Failure failure)
    {
        var value = failure.Value;
        _errors ??= ImmutableArray.CreateBuilder<object>();
        if (value is ValidationFailed failed)
        {
            _errors.AddRange(failed.Errors);
        }
        else
        {
            _errors.Add(value);
        }
    }

    /// <summary>
    /// Creates a <see cref="ValidationFailed"/> failure from the added errors.
    /// </summary>
    /// <exception cref="ArgumentException">No failure was added.</exception>
    public readonly Failure ToFailure()
        => new(new ValidationFailed(_errors?.ToImmutable() ?? []), typeof(ValidationFailed));
}
