using static Foam.Testing.Tests.Steps;

namespace Foam.Testing.Tests;

[Step]
internal sealed partial record ReadTwice(int Id)
{
    private IStep<int> Execute() => ReadNumber(Id).Then(number => Lookup(number + 1));
}
