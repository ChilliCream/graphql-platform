namespace Foam.Tests.PlanExplanation;

internal static partial class ValueSteps
{
    [Step]
    internal readonly partial record struct Keep<T>(T Value)
    {
        private T Execute() => Value;
    }
}
