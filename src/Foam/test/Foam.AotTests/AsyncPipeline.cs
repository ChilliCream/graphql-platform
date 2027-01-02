namespace Foam.AotTests;

[Step]
internal sealed partial record AsyncPipeline(int Value, Task Resume)
{
    private IStep<int> Execute() => Values.ReadLater(Value, Resume).Then(value => new Constant(value + 2));
}
