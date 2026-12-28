using static Foam.Flow;

namespace Foam.AspNetCore.Tests;

[Step]
internal sealed partial record RejectProduct
{
    private Result<int> Execute() => Error<ProductError>(new ProductNotFound(1));
}
