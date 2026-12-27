namespace Foam.Tests.PlanExplanation;

[Step]
internal readonly partial record struct NoteNumber(int Value)
{
    private void Execute() { }
}
