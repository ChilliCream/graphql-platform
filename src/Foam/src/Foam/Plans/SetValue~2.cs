namespace Foam;

/// <summary>
/// Stores the value of one <c>Validate</c> branch in the values of the group.
/// </summary>
/// <param name="values">The values of the group.</param>
/// <param name="value">The successful value of the branch.</param>
public delegate void SetValue<TValues, T>(ref TValues values, T value);
