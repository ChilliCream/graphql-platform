namespace Foam.AotTests;

[Step]
internal readonly partial record struct SyncPipeline(int Value)
{
    private IStep<int> Execute() => Steps.Constant(Value).Then(value => Steps.Constant(value + 1));
}
