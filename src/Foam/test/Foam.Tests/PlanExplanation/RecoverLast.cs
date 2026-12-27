using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record RecoverLast(int Id)
{
    private IStep<int> Execute()
        => Hold(Id)
            .Then(a =>
                Hold(a - 5)
                    .OrElse(error =>
                        error switch
                        {
                            Busy => Compute(0),
                            _ => error
                        }
                    )
            );
}
