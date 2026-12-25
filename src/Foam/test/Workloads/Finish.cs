using static Foam.Flow;

namespace Foam.Workloads;

[Step]
internal readonly partial record struct Finish(Entry Entry)
{
    private Result<Entry> Execute() => Ok(Complete(Entry));

    internal static Entry Complete(Entry entry) => entry;
}
