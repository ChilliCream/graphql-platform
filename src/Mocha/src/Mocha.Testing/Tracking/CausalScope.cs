namespace Mocha.Testing;

internal sealed class CausalScope(MessageTracker tracker)
    : RunScope(tracker, new RunLedger(tracker.Consumed))
{
    private readonly HashSet<string> _conversations = [with(StringComparer.Ordinal)];
    private readonly HashSet<string> _messages = [with(StringComparer.Ordinal)];
    private readonly HashSet<string> _tokens = [with(StringComparer.Ordinal)];

    public Func<TrackedMessage, bool>? Include { get; set; }

    public void IncludeConversation(string conversationId) => _conversations.Add(conversationId);

    public bool TryAccept(TrackedMessage item)
    {
        if (!Belongs(item))
        {
            return false;
        }

        Remember(item);
        Append(item, Ledger.Account(item));
        return true;
    }

    private bool Belongs(TrackedMessage item)
    {
        if (item.Stage == MessageStage.DispatchStarted
            && item.CausationId is null
            && (ReferenceEquals(item.Origin, this) || Include?.Invoke(item) == true))
        {
            return true;
        }

        return (item.ConversationId is { } conversation && _conversations.Contains(conversation))
            || (item.MessageId is { } message && _messages.Contains(message))
            || (item.CausationId is { } cause && _messages.Contains(cause))
            || (item.Token is { } token && _tokens.Contains(token));
    }

    private void Remember(TrackedMessage item)
    {
        if (item.ConversationId is { } conversation)
        {
            _conversations.Add(conversation);
        }

        if (item.MessageId is { } message)
        {
            _messages.Add(message);
        }

        if (item.Token is { } token)
        {
            _tokens.Add(token);
        }
    }
}
