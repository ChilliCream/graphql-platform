namespace Foam.AotTests;

[Step]
internal readonly partial record struct SyncPipeline(int Value)
{
    private IStep<int> Execute() => new Constant(Value).Then(value => new Constant(value + 1));
}
