using static Foam.Flow;
namespace Foam.Tests.PlanExplanation;

internal static partial class ProjectCalls
{
    [Step]
    internal sealed partial record FindOrPreview(int Id)
    {
        private IStep<Project> Execute()
            => new GetProjectById(Id).OrElse(error =>
                error switch
                {
                    ProjectNotFound missing => Ok(new Project(missing.Id, "Preview", false)),
                    _ => error
                }
            );
    }
}
