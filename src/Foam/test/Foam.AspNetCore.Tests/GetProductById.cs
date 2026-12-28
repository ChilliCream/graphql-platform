using static Foam.Flow;

namespace Foam.AspNetCore.Tests;

[Step]
internal readonly partial record struct GetProductById(int Id)
{
    private Result<Product> Execute() => Id == 1 ? Ok(new Product(Id, "Desk")) : Error(new ProductNotFound(Id));
}
