using Microsoft.AspNetCore.Http.HttpResults;

namespace Foam.AspNetCore.AotTests;

internal static partial class Products
{
    [Step]
    internal sealed partial record ReturnProductOrNotFound(int Id)
    {
        private Results<Ok<Product>, NotFound> Execute()
            => Id == 1 ? TypedResults.Ok(new Product(Id, $"P{Id}")) : TypedResults.NotFound();
    }
}
