using static Mocha.EntityFrameworkCore.Postgres.Properties.PostgresResources;

namespace Mocha.Inbox;

internal static class ThrowHelper
{
    public static InvalidOperationException InboxAfterOtherTransaction(
        Type contextType,
        Type otherContextType)
        => new(string.Format(
            ThrowHelper_InboxAfterOtherTransaction,
            contextType.FullName,
            otherContextType.FullName));

    public static InvalidOperationException InboxBeforeTransaction(Type contextType)
        => new(string.Format(ThrowHelper_InboxBeforeTransaction, contextType.FullName));
}
