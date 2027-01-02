using static Foam.Flow;
namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record ReadSeveralProjects(int First, int Second, int Third, int Fourth)
{
    private IStep<(Project, Project, Project, Project)> Execute()
        => WhenAll(
            new GetProjectById(First),
            new GetProjectById(Second),
            new GetProjectById(Third),
            new GetProjectById(Fourth));
}
