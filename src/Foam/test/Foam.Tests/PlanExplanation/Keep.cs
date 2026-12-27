namespace Foam.Tests.PlanExplanation;

[Step]
internal readonly partial record struct Keep<T>(T Value)
{
    private T Execute() => Value;
}
