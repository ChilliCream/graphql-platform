using static Foam.Flow;
using static Foam.Tests.PlanExplanation.Steps;

namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record NestedAfter(int Id, CancellationToken Token)
{
    private IStep<int> Execute()
        => Hold(Id)
            .Then(a =>
                Using(
                        Hold(a - 1),
                        lease =>
                            Provide(
                                WhenAll(
                                    Hold(lease).Do(Note("check")).Finally(Note("branch cleanup")),
                                    Hold(lease - 5)
                                        .OrElse(error =>
                                            error switch
                                            {
                                                Busy => Compute(0),
                                                _ => error
                                            }
                                        )),
                                Token,
                                () => Error(new AccessDenied(lease))),
                        _ => Note("release"))
                    .Then(pair => Compute(pair.Item1 + pair.Item2))
                    .Finally(Note("outside cleanup"))
            );
}
