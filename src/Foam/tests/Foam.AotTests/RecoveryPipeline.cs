namespace Foam.AotTests;

[Step]
internal sealed partial record RecoveryPipeline(int Value)
{
    private IStep<int> Execute()
        => Steps
            .RejectValue()
            .OrElse(failure =>
                failure switch
                {
                    Missing => Steps.Constant(Value),
                    _ => failure
                }
            );
}
