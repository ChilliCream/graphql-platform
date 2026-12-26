using static Foam.Flow;

namespace Foam.Testing.Tests;

[Step]
internal readonly partial record struct ReadNumber(int Id)
{
    private Result<int> Execute() => Id >= 0 ? Ok(Id) : Error(new Missing(Id));
}
