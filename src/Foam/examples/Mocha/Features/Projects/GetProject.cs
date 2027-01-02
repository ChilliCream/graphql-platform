using Foam;
using static Foam.Flow;

namespace ProjectMessaging;

[Step]
public sealed partial record GetProject(int Id) : Mocha.Mediator.IQuery<GetProject.Result>
{
    private Result<Project> Execute(ProjectStore store) => Id == 1 ? Ok(store.Current) : Error(new Missing());
}
