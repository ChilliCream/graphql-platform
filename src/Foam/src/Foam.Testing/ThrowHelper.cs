namespace Foam.Testing;

internal static class ThrowHelper
{
    internal static ArgumentException NoMatchingCall()
        => new("The selector did not match any call in the plan.", "select");

    internal static ArgumentException UndeclaredError(Type stepType, Type errorType)
        => new($"The call to '{stepType}' does not declare the error '{errorType}'.", "error");

    internal static ArgumentException IncompatibleValue(Type stepType, Type expected, Type actual)
        => new($"The call to '{stepType}' returns '{expected}', not '{actual}'.", "value");
}
