using static Foam.Flow;

namespace Foam.AspNetCore.Tests;

[Step]
internal sealed partial record RejectWithDynamicError
{
    private Result<int> Execute() => Error<IProductError>((IProductError)(object)new DynamicProductError());
}
