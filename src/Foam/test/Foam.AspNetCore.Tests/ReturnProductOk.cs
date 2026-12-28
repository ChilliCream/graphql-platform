using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Foam.AspNetCore.Tests;

[Step]
internal sealed partial record ReturnProductOk(Product Product)
{
    private Ok<Product> Execute() => TypedResults.Ok(Product);
}
