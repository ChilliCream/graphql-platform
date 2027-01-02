# Foam.AspNetCore

`Foam.AspNetCore` runs the step returned by an ASP.NET Core Minimal API handler and writes the HTTP response. The package includes Foam and its compiler support.

Create a web project with `dotnet new web` and the .NET 11 SDK. Add `Foam.AspNetCore` and replace `Program.cs` with this example. The endpoint looks up a product by ID and maps a missing product to 404.

```csharp
using Catalog;
using Foam;
using static Foam.Flow;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

app.MapGet("/products/{id:int}", (int id) => Products.GetById(id))
    .MapError((ProductNotFound error) => TypedResults.NotFound(error));

app.Run();

namespace Catalog
{
    public sealed record Product(int Id, string Name);
    public sealed record ProductNotFound(int Id);

    public static partial class Products
    {
        [Step]
        public readonly partial record struct GetById(int Id)
        {
            private Result<Product> Execute()
                => Id == 1
                    ? Ok(new Product(Id, "Desk"))
                    : Error(new ProductNotFound(Id));
        }
    }
}
```

Run the app and request `/products/1` to get 200 with `{"id":1,"name":"Desk"}`. Request `/products/2` to get 404 with `{"id":2}`.

You don't need `AddFoam()` for a handler that returns a step. Register any services your steps use. Foam resolves them from the request scope and passes the request's cancellation token to the step.

See [HTTP endpoints](https://chillicream.com/docs/foam/hosting#http-endpoints) for shared error mappings, the startup check, OpenAPI, Native AOT and when to inject an executor instead.
