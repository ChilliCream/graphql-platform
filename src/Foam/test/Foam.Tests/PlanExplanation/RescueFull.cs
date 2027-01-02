using static Foam.Flow;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record RescueFull(IStep<int> Next)
{
    private IStep<int> Execute()
        => Next.OrElse(error =>
            error switch
            {
                Folders.Full => Ok(1),
                Files.Full => Ok(2),
                _ => error
            }
        );
}
