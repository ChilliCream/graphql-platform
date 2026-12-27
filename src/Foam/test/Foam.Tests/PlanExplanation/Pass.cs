namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record Pass<T>(IStep<T> Next)
{
    private IStep<T> Execute() => Next;
}
