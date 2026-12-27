using static Foam.Flow;
using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record ReadSeveralProjects(int First, int Second, int Third, int Fourth)
{
    private IStep<(Project, Project, Project, Project)> Execute()
        => WhenAll(GetProjectById(First), GetProjectById(Second), GetProjectById(Third), GetProjectById(Fourth));
}
