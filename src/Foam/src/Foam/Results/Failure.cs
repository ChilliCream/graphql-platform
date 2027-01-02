namespace Foam;

/// <summary>
/// A declared failure tagged with its contract type.
/// </summary>
public readonly struct Failure
{
    private readonly object? _value;
    private readonly Type? _type;

    internal Failure(object value, Type type)
    {
        _value = value;
        _type = type;
    }

    internal bool IsInitialized => _value is not null;

    /// <summary>
    /// The error passed to Error.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The failure is uninitialized.
    /// </exception>
    public object Value => _value ?? throw ThrowHelper.Uninitialized();

    /// <summary>
    /// The type the failure was declared with.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The failure is uninitialized.
    /// </exception>
    public Type Type => _type ?? throw ThrowHelper.Uninitialized();
}
