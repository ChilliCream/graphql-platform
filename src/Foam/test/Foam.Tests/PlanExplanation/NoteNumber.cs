namespace Foam.Tests.PlanExplanation;

internal static partial class ValueSteps
{
    [Step]
    internal readonly partial record struct NoteNumber(int Value)
    {
        private void Execute() { }
    }
}
