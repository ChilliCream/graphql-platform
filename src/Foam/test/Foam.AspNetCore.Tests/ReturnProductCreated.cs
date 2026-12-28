using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Foam.AspNetCore.Tests;

[Step]
internal sealed partial record ReturnProductCreated(Product Product)
{
    private Created<Product> Execute() => TypedResults.Created($"/products/{Product.Id}", Product);
}
