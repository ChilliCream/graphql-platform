namespace Foam.Testing.Tests;

[Step]
internal sealed partial record ReadTwice(int Id)
{
    private IStep<int> Execute() => Reads.ReadNumber(Id).Then(number => new Lookup(number + 1));
}
