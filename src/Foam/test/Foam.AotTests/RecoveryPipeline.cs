namespace Foam.AotTests;

[Step]
internal sealed partial record RecoveryPipeline(int Value)
{
    private IStep<int> Execute()
        => Values
            .RejectValue()
            .OrElse(failure =>
                failure switch
                {
                    Missing => new Constant(Value),
                    _ => failure
                }
            );
}
