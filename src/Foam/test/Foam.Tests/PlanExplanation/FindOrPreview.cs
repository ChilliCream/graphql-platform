using static Foam.Flow;
using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record FindOrPreview(int Id)
{
    private IStep<Project> Execute()
        => GetProjectById(Id)
            .OrElse(error =>
                error switch
                {
                    ProjectNotFound missing => Ok(new Project(missing.Id, "Preview", false)),
                    _ => error
                }
            );
}
