namespace Foam.Tests.PlanExplanation;

[Step]
internal readonly partial record struct MayEdit([Proves<Writable>(When = true)] Project Project)
{
    private bool Execute() => Project.Writable;
}
