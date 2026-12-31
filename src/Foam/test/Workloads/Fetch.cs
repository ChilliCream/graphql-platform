using static Foam.Flow;

namespace Foam.Workloads;

internal static partial class Entries
{
    [Step]
    internal readonly partial record struct Fetch(Entry Entry, bool Suspend)
    {
        private async ValueTask<Result<Entry>> Execute() => Ok(await ReadAsync(Entry, Suspend).ConfigureAwait(false));

        internal static async ValueTask<Entry> ReadAsync(Entry entry, bool suspend)
        {
            if (suspend)
            {
                await Task.Yield();
            }

            return entry;
        }
    }
}
