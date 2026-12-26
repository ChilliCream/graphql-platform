namespace Foam;

public static partial class Flow
{
    /// <summary>
    /// Acquires a resource and disposes it on every exit, including when constructing the body throws.
    /// Resources that implement both disposal interfaces are disposed asynchronously.
    /// </summary>
    public static IStep<T> Using<TResource, T>(IStep<TResource> acquire, Func<TResource, IStep<T>> body)
    {
        ArgumentNullException.ThrowIfNull(acquire);
        ArgumentNullException.ThrowIfNull(body);

        if (!DisposableResource<TResource>.IsSupported)
        {
            throw ThrowHelper.NonDisposableResource(nameof(acquire));
        }

        return CreateUsingStep(acquire, body);
    }

    /// <summary>
    /// Acquires a resource and runs the supplied release step once on every exit after acquisition.
    /// The release step owns all cleanup, including any disposal.
    /// </summary>
    public static IStep<T> Using<TResource, T>(
        IStep<TResource> acquire,
        Func<TResource, IStep<T>> body,
        Func<TResource, IStep<Unit>> release)
    {
        ArgumentNullException.ThrowIfNull(acquire);
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(release);

        return CreateUsingStep(acquire, body, release);
    }

    private static class DisposableResource<TResource>
    {
        private static readonly Type s_type = Nullable.GetUnderlyingType(typeof(TResource)) ?? typeof(TResource);

        public static bool IsSupported { get; } =
            typeof(IAsyncDisposable).IsAssignableFrom(s_type) || typeof(IDisposable).IsAssignableFrom(s_type);
    }

    private static UsingStep<TResource, T> CreateUsingStep<TResource, T>(
        IStep<TResource> acquire,
        Func<TResource, IStep<T>> body,
        Func<TResource, IStep<Unit>>? release = null)
        => new(acquire, body, release);
}
