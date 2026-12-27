using static Foam.Flow;
using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record PickProject(int Kind)
{
    private IStep<Project> Execute()
        => Kind switch
        {
            40 => GetProjectById(1),
            10 => Ok(new Project(Kind, "Preview", false)),
            _ => GetProjectById(Kind)
        };
}
