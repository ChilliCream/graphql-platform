using static Foam.Flow;

namespace Foam.Testing.Tests;

[Step]
internal sealed partial record ValidateNumbers(int Id)
{
    private IStep<int> Execute()
        => Validate(Reads.ReadNumber(Id), Reads.ReadNumber(Id + 1)).Map((first, second) => first + second);
}
