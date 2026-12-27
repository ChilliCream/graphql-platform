namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record Renamed(IStep<int> Next)
{
    private IStep<int> Execute() => Next.MapError(_ => new Denied(8));
}
