using Foam.Tests.PlanExplanation.Files;
using Foam.Tests.PlanExplanation.Folders;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record ConfirmBoth(int Id)
{
    private IStep<Project> Execute()
        => new GetProjectById(Id)
            .Do(item => new ConfirmFolder(item))
            .Do(item => new ConfirmFile(item))
            .Then(item => ProjectCalls.Move(item, item));
}

[Step]
internal sealed partial record ConfirmBothGrouped(int Id)
{
    private IStep<Project> Execute()
        => new GetProjectById(Id)
            .Do(item => Folders.Checks.ConfirmFolder(item))
            .Do(item => Files.Checks.ConfirmFile(item))
            .Then(item => ProjectCalls.Move(item, item));
}
