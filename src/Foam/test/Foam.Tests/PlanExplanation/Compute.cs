namespace Foam.Tests.PlanExplanation;

[Step]
internal readonly partial record struct Compute(int Value)
{
    private int Execute() => Value;
}
