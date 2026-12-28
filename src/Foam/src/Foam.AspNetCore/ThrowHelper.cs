namespace Foam.AspNetCore;

internal static class ThrowHelper
{
    public static InvalidOperationException UnmappedError(Type error)
        => new($"The step of this endpoint returned the declared error '{error}', which has no response.");
}
