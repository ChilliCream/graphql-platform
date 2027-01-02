using static Foam.Flow;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record RescueBusy(IStep<int> Next)
{
    private IStep<int> Execute()
        => Next.OrElse(error =>
            error switch
            {
                Busy => Ok(0),
                _ => error
            }
        );
}
