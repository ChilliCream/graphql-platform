namespace Foam.AotTests;

[Step]
internal sealed partial record AsyncPipeline(int Value, Task Resume)
{
    private IStep<int> Execute() => Steps.ReadLater(Value, Resume).Then(value => Steps.Constant(value + 2));
}
