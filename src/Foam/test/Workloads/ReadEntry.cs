using static Foam.Workloads.EntriesExtensions;

namespace Foam.Workloads;

[Step]
public sealed partial record ReadEntry(Entry Entry, bool Suspend)
{
    internal IStep<Entry> BuildFluent() => Execute();

    private IStep<Entry> Execute() => Fetch(Entry, Suspend).Do(Check).Then(entry => Finish(entry));
}
