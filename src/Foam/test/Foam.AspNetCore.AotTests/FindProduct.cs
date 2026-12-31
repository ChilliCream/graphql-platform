using static Foam.Flow;

namespace Foam.AspNetCore.AotTests;

internal static partial class Products
{
    [Step]
    internal sealed partial record FindProduct(int Id)
    {
        private Result<Product> Execute() => Id == 1 ? Ok(new Product(Id, "P1")) : Error(new ProductNotFound(Id));
    }
}
