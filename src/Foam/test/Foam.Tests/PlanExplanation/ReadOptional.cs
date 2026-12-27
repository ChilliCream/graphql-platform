namespace Foam.Tests.PlanExplanation;

[Step]
internal readonly partial record struct ReadOptional
{
    private int Execute([Scoped] Project? project) => project?.Id ?? 0;
}
