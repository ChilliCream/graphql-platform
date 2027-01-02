using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Foam.AspNetCore.Tests;

[Step]
internal sealed partial record ReturnProductOrNotFound(Product Product)
{
    private Results<Ok<Product>, NotFound> Execute()
        => Product.Id == 1 ? TypedResults.Ok(Product) : TypedResults.NotFound();
}
