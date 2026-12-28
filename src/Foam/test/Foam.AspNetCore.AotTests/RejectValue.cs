using static Foam.Flow;

namespace Foam.AspNetCore.AotTests;

[Step]
internal sealed partial record RejectValue<T>(T Value)
{
    private Result<int> Execute() => Error(new ProductNotFound(3));
}
