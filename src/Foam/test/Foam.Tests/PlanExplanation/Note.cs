namespace Foam.Tests.PlanExplanation;

internal static partial class ValueSteps
{
    [Step]
    internal readonly partial record struct Note(string Name = "")
    {
        private void Execute() { }
    }
}
