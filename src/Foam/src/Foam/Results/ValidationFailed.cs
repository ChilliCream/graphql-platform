using System.Collections.Immutable;
using System.Text;

namespace Foam;

/// <summary>
/// The declared failures that <c>Validate</c> collected from its steps, in written order.
/// </summary>
/// <remarks>
/// The list holds the error values without the types they were declared with. Match a value with a C# pattern.
/// </remarks>
public sealed record ValidationFailed
{
    /// <summary>
    /// Creates a failure from the collected errors.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// <paramref name="errors"/> is uninitialized or empty, or contains a null entry.
    /// </exception>
    public ValidationFailed(ImmutableArray<object> errors)
    {
        if (errors.IsDefaultOrEmpty || errors.Contains(null!))
        {
            throw new ArgumentException("Supply at least one error and no null entries.", nameof(errors));
        }

        Errors = errors;
    }

    /// <summary>
    /// The errors in the written order of their steps. There is at least one.
    /// </summary>
    public ImmutableArray<object> Errors { get; }

    /// <summary>
    /// Compares the errors one by one, in order.
    /// </summary>
    public bool Equals(ValidationFailed? other) => other is not null && Errors.SequenceEqual(other.Errors);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var error in Errors)
        {
            hash.Add(error);
        }

        return hash.ToHashCode();
    }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Errors = [").AppendJoin(", ", Errors).Append(']');
        return true;
    }
}
