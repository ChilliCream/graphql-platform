namespace Foam.Tests.PlanExplanation;

internal static partial class ValueSteps
{
    [Step]
    internal readonly partial record struct Compute(int Value)
    {
        private int Execute() => Value;
    }
}
