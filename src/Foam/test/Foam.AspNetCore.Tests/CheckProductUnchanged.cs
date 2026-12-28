using static Foam.Flow;

namespace Foam.AspNetCore.Tests;

[Step]
internal sealed partial record CheckProductUnchanged(int Id)
{
    private Result<int> Execute() => Error(new ProductChanged(Id));
}
