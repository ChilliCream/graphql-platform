using Foam;

namespace ProjectMessaging;

[Step]
public sealed partial record RenameProject(int Id, string Name) : Mocha.Mediator.ICommand<RenameProject.Result>
{
    private IStep<Project> Execute() => new GetProject(Id).Then(project => Projects.Write.Rename(project, Name));
}
