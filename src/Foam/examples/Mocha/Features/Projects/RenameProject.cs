using Foam;
using static Projects.Steps;

namespace Projects;

[Step]
public sealed partial record RenameProject(int Id, string Name) : Mocha.Mediator.ICommand<RenameProject.Result>
{
    private IStep<Project> Execute() => GetProject(Id).Then(project => Rename(project, Name));
}
