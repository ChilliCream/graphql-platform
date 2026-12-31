using static Foam.Flow;

namespace Foam.Workloads;

internal static partial class Entries
{
    [Step]
    internal readonly partial record struct Check(Entry Entry)
    {
        private Result<Unit> Execute() => CheckEntry(Entry) is { } error ? Error(error) : Ok();

        internal static Invalid? CheckEntry(Entry entry) => entry.Id >= 0 ? null : new Invalid();
    }
}
