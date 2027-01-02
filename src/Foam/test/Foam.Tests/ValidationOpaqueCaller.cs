namespace Foam.Tests;

[Step]
internal sealed partial record ValidationOpaqueCaller(IStep<int> Child)
{
    private IStep<int> Execute() => new ValidationWrapper(Child);
}
