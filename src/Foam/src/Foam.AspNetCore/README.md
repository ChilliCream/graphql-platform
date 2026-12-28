# Foam.AspNetCore

`Foam.AspNetCore` lets a minimal API handler return a Foam step. The endpoint runs the step and responds with its value. The package brings in Foam and its compiler support.

Create a project with `dotnet new web`, using the .NET 11 SDK. Add the package and replace `Program.cs` with this example. It has one endpoint that lists the products of a category.

```csharp
using Foam;
using static Steps;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<ProductStore>();

var app = builder.Build();
app.MapGet("/products", (string category) => FindProducts(category));
app.Run();

internal sealed record Product(int Id, string Name, string Category);

internal sealed class ProductStore
{
    private readonly Product[] _products = [new(1, "Desk", "office"), new(2, "Lamp", "home")];

    public Product[] Find(string category) => _products.Where(product => product.Category == category).ToArray();
}

[Step]
internal readonly partial record struct FindProducts(string Category)
{
    private Product[] Execute(ProductStore store) => store.Find(Category);
}
```

Run the app and request `/products?category=office` to get `[{"id":1,"name":"Desk","category":"office"}]`.

ASP.NET Core binds the parameters of the handler, here `category` from the query string. The step gets its services from the scope of the request, and its `CancellationToken` is canceled when the client disconnects. The endpoint works without a call to `AddFoam()`. Call it to register a listener that observes the steps.

`MapGet`, `MapPost`, `MapPut`, `MapPatch` and `MapDelete` accept such a handler with up to eight parameters. To pass more, group them in one type with `[AsParameters]`.

## The response

The value of the step is the response, with status 200. A string is written as text and any other value as JSON. If the value is an `IResult`, it writes the response itself. A step without a value, whose `Execute` method returns `Result<Unit>`, gives status 204 and no body.

Endpoint filters see the step's value on success and the mapped `IResult` on failure, not the step itself.

Use `MapError` to give a declared error an HTTP response. You can put a mapping on the app, on a route group, or on a route. The nearest mapping wins. No service registration is needed.

```csharp
app.MapError((ProductNotFound error) => TypedResults.NotFound(error));

var products = app.MapGroup("/products");
products.MapError((AccessDenied error) => TypedResults.Json(error, statusCode: 403));
products.MapGet("/{id:int}", (int id) => GetProductById(id));
products.MapDelete("/{id:int}", (int id) => DeleteProduct(id))
    .MapError((ProductNotFound error) => TypedResults.Ok());
```

If no mapping covers a declared error, startup fails with [FOAM931](https://chillicream.com/docs/foam/diagnostics/foam931), which names the endpoint and the error. If you map Foam endpoints only on route groups or only through `UseEndpoints` in a `Map` branch or a host without `WebApplication`, the check runs just after the server starts and stops the app with exit code 1 on failure.

OpenAPI describes the step's success value and the responses from error mappings that supply metadata, not `IStep`. For `TypedResults.Json` with a status code, add `.Produces<T>(statusCode)` on the route. For `TypedResults.Problem`, add `.ProducesProblem(statusCode)`. Write the error type on the lambda parameter, as in `MapError((ProductNotFound error) => TypedResults.NotFound(error))`: `MapError<ProductNotFound>(...)` does not add the status to the document.

For Native AOT, use inline handler lambdas with parameter types that the Foam generator can name. Register a source-generated JSON context for request bodies and response values. Form-bound classes and structs with `BindAsync` are not supported under Native AOT. Structs that implement `IEndpointParameterMetadataProvider` are also not supported under Native AOT.
