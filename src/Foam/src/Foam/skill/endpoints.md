# Return a step from a Minimal API handler

`Foam.AspNetCore` runs the step a Minimal API handler returns and writes the HTTP response. Add the package to the web project that maps the routes. This example uses the steps and model from [SKILL.md](SKILL.md). Call `ProjectEndpoints.Map(app)` after `builder.Build()` and before `app.Run()`.

```csharp
// ProjectEndpoints.cs
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace ProjectTracker;

public static class ProjectEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapError((ProjectNotFound error) => TypedResults.NotFound(error));

        var projects = app.MapGroup("/projects");
        projects.MapGet("/{id:int}", (int id) => Projects.GetById(id));
        projects.MapPut("/{id:int}", (int id, string name) => new RenameProject(id, name))
            .MapError((AccessDenied error) => TypedResults.Json(error, statusCode: 403))
            .Produces<AccessDenied>(403);
    }
}
```

## Choose the handler

- Register `ProjectStore` and the other services the steps use. A step endpoint needs no `AddFoam()`. It uses the request scope and `HttpContext.RequestAborted`.
- Pass a synchronous lambda directly to `MapGet`, `MapPost`, `MapPut`, `MapPatch` or `MapDelete`. ASP.NET Core binds up to eight handler parameters. Group related inputs with `[AsParameters]`. Keep asynchronous work in a leaf.
- Return a grouped factory call or a new operation. Put a chain or wrapper in a named `[Step]` so Foam can see its errors. A method group or a handler that returns a task can select an ASP.NET Core overload that writes the step itself as JSON ([FOAM605](../diagnostics/foam605.md)). When replacing a method group, repeat `[Authorize]`, `[FromHeader]` and default values on the lambda.
- Return `RenameProject`, not the guarded `Projects.Write.Rename` ([FOAM410](../diagnostics/foam410.md)). Keep the lookup and `where Projects.CanWrite(project)` separate inside the operation.
- Success gives 200 with JSON, plain text for a string, or 204 for `Unit`. An `IResult` writes its own response. For 201 with `Location`, register `builder.Services.AddFoam()` and inject `IStepExecutor` into an ordinary handler. Run the step and handle its result yourself, as in [Hosting](../hosting.md#choose-a-different-success-response).

## Map each expected error

- Call `MapError` on the route, an enclosing group or the app. The nearest matching mapping wins. A base type or interface covers derived errors. Foam tries the actual error type first, then the declared type. Within one level it prefers a more specific match.
- Check startup for [FOAM931](../diagnostics/foam931.md). A generated step needs a mapping for every declared error. With only group routes and no app mapping, the check runs just after startup and stops the app on failure. Otherwise an app mapping or a direct step route with declared errors enables the check before the server listens.
- Endpoint filters see the value on success, `NoContent` for `Unit` and the mapped `IResult` on failure. Exceptions go to the application's exception handler.

## Describe responses in OpenAPI

- Write the error type on the lambda parameter so Foam can infer the typed result. Specifying only the error type as a generic argument to `MapError` loses the status in OpenAPI.
- Add `.Produces<AccessDenied>(403)` for `TypedResults.Json` with status 403 and `.ProducesProblem(403)` for `TypedResults.Problem` with that status. For a response without a body use `.Produces(404)` on the route. `[ProducesResponseType(404)]` without a type on the handler documents `IStep` instead.
- If only the runtime error implements a mapped interface, OpenAPI cannot infer that response from the declared type. Add `.Produces` to the route.

## Publish with Native AOT

- Register a `JsonSerializerContext` for request bodies, values and serialized errors. With OpenAPI, include nullable value parameters too, for example `[JsonSerializable(typeof(int?))]`.
- For a grouped step in the same project, use `Projects.GetById(id)` rather than `new Projects.GetById(id)` to avoid CS9144.
- Use concrete parameter types visible to generated code. Use a class for `BindAsync` or `IEndpointParameterMetadataProvider`, not a struct. Bind individual form fields rather than a form class ([FOAM609](../diagnostics/foam609.md)).
