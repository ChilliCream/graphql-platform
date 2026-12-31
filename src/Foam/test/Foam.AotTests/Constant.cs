namespace Foam.AotTests;

[Step]
internal readonly partial record struct Constant(int Value)
{
    private IStep<int> Execute() => Values.ReadValue(Value);
}
