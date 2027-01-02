using Microsoft.AspNetCore.Http.HttpResults;

namespace Foam.AspNetCore.AotTests;

internal static partial class Products
{
    [Step]
    internal sealed partial record ReturnProductOk(int Id)
    {
        private Ok<Product> Execute() => TypedResults.Ok(new Product(Id, $"P{Id}"));
    }
}
