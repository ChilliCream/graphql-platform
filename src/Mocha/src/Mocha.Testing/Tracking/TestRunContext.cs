namespace Mocha.Testing;

internal static class TestRunContext
{
    private static readonly AsyncLocal<Root?> s_current = new();

    public static CausalScope? Current(MessageTracker tracker)
        => s_current.Value?.Scope is { } scope && ReferenceEquals(scope.Tracker, tracker)
            ? scope
            : null;

    public static async Task InvokeAsync(
        CausalScope? scope,
        Func<CancellationToken, ValueTask> action,
        CancellationToken cancellationToken)
    {
        if (scope is null)
        {
            await action(cancellationToken).ConfigureAwait(false);
            return;
        }

        var root = new Root(scope);
        s_current.Value = root;
        try
        {
            await action(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            root.Scope = null;
        }
    }

    private sealed class Root(CausalScope scope)
    {
        private volatile CausalScope? _scope = scope;

        public CausalScope? Scope
        {
            get => _scope;
            set => _scope = value;
        }
    }
}
