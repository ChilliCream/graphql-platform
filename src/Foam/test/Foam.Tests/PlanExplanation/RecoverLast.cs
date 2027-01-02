namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record RecoverLast(int Id)
{
    private IStep<int> Execute()
        => ValueSteps
            .Hold(Id)
            .Then(a =>
                ValueSteps
                    .Hold(a - 5)
                    .OrElse(error =>
                        error switch
                        {
                            Busy => ValueSteps.Compute(0),
                            _ => error
                        }
                    )
            );
}
