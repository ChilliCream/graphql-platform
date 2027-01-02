using static Foam.Flow;

namespace Foam.Tests.PlanExplanation;

[Step]
internal readonly partial record struct GetProjectById(int Id)
{
    private async ValueTask<Result<Project>> Execute(ProjectStore store)
        => await store.FindAsync(Id) is { } project ? Ok(project) : Error(new ProjectNotFound(Id));
}
