using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record ConfirmBoth(int Id)
{
    private IStep<Project> Execute()
        => GetProjectById(Id)
            .Do(Folders.Steps.ConfirmFolder)
            .Do(Files.Steps.ConfirmFile)
            .Then(item => Move(item, item));
}
