namespace Mocha;

/// <summary>
/// Scoped service that holds a reference to the current <see cref="IConsumeContext"/>
/// during message consumption. Used by <see cref="DefaultMessageBus"/> to automatically
/// propagate ConversationId and CausationId when publishing or sending from within a handler.
/// </summary>
public sealed class ConsumeContextAccessor
{
    private static readonly AsyncLocal<Holder?> s_ambient = new();
    private Holder? _holder;

    public IConsumeContext? Context
    {
        get => _holder?.Context ?? s_ambient.Value?.Context;
        set
        {
            if (_holder is { } current)
            {
                current.Context = null;
                _holder = null;
            }

            if (value is not null)
            {
                s_ambient.Value = _holder = new Holder { Context = value };
            }
        }
    }

    private sealed class Holder
    {
        public IConsumeContext? Context;
    }
}
