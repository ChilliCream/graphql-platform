namespace Foam.Tests.PlanExplanation;

[Step]
internal readonly partial record struct Note(string Name = "")
{
    private void Execute() { }
}
