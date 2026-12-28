using static Foam.Flow;

namespace Foam.AspNetCore.Tests;

[Step]
internal readonly partial record struct DeleteProduct(int Id)
{
    private Result<Unit> Execute() => Ok();
}
