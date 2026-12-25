using static Foam.Workloads.Steps;

namespace Foam.Workloads;

[Step]
public sealed partial record ReadEntry(Entry Entry, bool Suspend)
{
    internal IStep<Entry> BuildFluent() => Execute();

    private IStep<Entry> Execute() => Fetch(Entry, Suspend).Do(Steps.Check).Then(entry => Finish(entry));
}
