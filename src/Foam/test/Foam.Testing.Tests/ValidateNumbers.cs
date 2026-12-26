using static Foam.Flow;
using static Foam.Testing.Tests.Steps;

namespace Foam.Testing.Tests;

[Step]
internal sealed partial record ValidateNumbers(int Id)
{
    private IStep<int> Execute() => Validate(ReadNumber(Id), ReadNumber(Id + 1)).Map((first, second) => first + second);
}
