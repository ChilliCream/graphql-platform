using Microsoft.AspNetCore.Http;

namespace Foam.AspNetCore.Tests;

[Step]
internal readonly partial record struct AcceptProduct(int Id)
{
    private IResult Execute() => TypedResults.Accepted($"/products/{Id}");
}
