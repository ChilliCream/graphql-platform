using static Foam.Flow;
namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record NestedAfter(int Id, CancellationToken Token)
{
    private IStep<int> Execute()
        => ValueSteps
            .Hold(Id)
            .Then(a =>
                Using(
                        ValueSteps.Hold(a - 1),
                        lease =>
                            Provide(
                                WhenAll(
                                    ValueSteps
                                        .Hold(lease)
                                        .Do(ValueSteps.Note("check"))
                                        .Finally(ValueSteps.Note("branch cleanup")),
                                    ValueSteps
                                        .Hold(lease - 5)
                                        .OrElse(error =>
                                            error switch
                                            {
                                                Busy => ValueSteps.Compute(0),
                                                _ => error
                                            }
                                        )),
                                Token,
                                () => Error(new AccessDenied(lease))),
                        _ => ValueSteps.Note("release"))
                    .Then(pair => ValueSteps.Compute(pair.Item1 + pair.Item2))
                    .Finally(ValueSteps.Note("outside cleanup"))
            );
}
