namespace Foam.Tests.PlanExplanation;

internal static partial class ValueSteps
{
    [Step]
    internal sealed partial record Pass<T>(IStep<T> Next)
    {
        private IStep<T> Execute() => Next;
    }
}
