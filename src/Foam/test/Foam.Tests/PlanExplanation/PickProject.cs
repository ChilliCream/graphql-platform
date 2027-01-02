using static Foam.Flow;
namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record PickProject(int Kind)
{
    private IStep<Project> Execute()
        => Kind switch
        {
            40 => new GetProjectById(1),
            10 => Ok(new Project(Kind, "Preview", false)),
            _ => new GetProjectById(Kind)
        };
}
