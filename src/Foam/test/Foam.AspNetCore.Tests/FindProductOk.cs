using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using static Foam.Flow;

namespace Foam.AspNetCore.Tests;

[Step]
internal sealed partial record FindProductOk(Product Product)
{
    private Result<Ok<Product>> Execute()
        => Product.Id == 1 ? Ok(TypedResults.Ok(Product)) : Error(new ProductNotFound(Product.Id));
}
