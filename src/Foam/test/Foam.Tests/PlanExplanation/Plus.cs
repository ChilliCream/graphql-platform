namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record Plus(IStep<int> Next)
{
    private IStep<int> Execute() => Next.Map(v => v + 1);
}
