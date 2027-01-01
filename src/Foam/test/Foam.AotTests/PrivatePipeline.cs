namespace Foam.AotTests;

[Step]
internal sealed partial record PrivatePipeline(int Value)
{
    private IStep<int> Execute() => Load(Value).Then(value => Load(value + 1));

    private IStep<int> Load(int value) => Read(value);

    private static IStep<int> Read(int value) => Values.ReadValue(value);
}
