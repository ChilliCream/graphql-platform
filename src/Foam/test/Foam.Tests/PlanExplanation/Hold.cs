using static Foam.Flow;

namespace Foam.Tests.PlanExplanation;

internal static partial class ValueSteps
{
    [Step]
    internal readonly partial record struct Hold(int Value)
    {
        private Result<int> Execute() => Value < 0 ? Error(new Busy()) : Ok(Value);
    }
}
