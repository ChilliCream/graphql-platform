---
title: "FOAM605"
metaTitle: "FOAM605: Step not run by the endpoint - Foam"
description: "Return a step from a handler that selects a Foam endpoint overload."
---

FOAM605 reports a route handler that returns a step to ASP.NET Core instead of Foam.

# What you saw

```text wrap
'MapGet' does not run the step that this handler returns. ASP.NET Core writes the step itself as JSON. 'GetById' is a method group. Write a lambda: '(int id) => GetById(id)'. See https://chillicream.com/docs/foam/diagnostics/foam605 or docs/diagnostics/foam605.md in the Foam package.
```

# Why it fires

When the call selects an ASP.NET Core overload instead of a Foam overload, ASP.NET Core writes the returned step as JSON without executing it. This can expose the inputs stored on the step record. The diagnostic tells you how to select the Foam overload.

# How to fix it

## The project does not reference Foam.AspNetCore

Add `Foam.AspNetCore` to the project where you map the route. The package adds overloads for step handlers in the `Microsoft.AspNetCore.Builder` namespace.

## The mapping method has no Foam overload

Use `MapGet`, `MapPost`, `MapPut`, `MapPatch`, or `MapDelete`. `Map`, `MapMethods`, and `MapFallback` have no Foam overload. If you need one of those methods, keep an ordinary ASP.NET Core handler that runs the step with `IStepExecutor` and returns the response, not the step.

## The handler returns a task

Return the step without `async`, `Task<T>`, or `ValueTask<T>`. Do the asynchronous work inside a leaf so Foam can run it.

## The handler hides the error types

A fluent chain such as `Projects.GetById(id).Map(project => project.Name)` returns `IStep<T>`, which does not list the errors. The same applies to wrappers whose error types depend on their child step. Declare a `[Step]` whose `Execute` returns the expression and return that step from the handler. Foam can then infer the errors from the composition.

## The handler is a method group

These examples use a step that returns a project:

```csharp
using Foam;

namespace ProjectTracker;

public static partial class Projects
{
    [Step]
    public sealed partial record GetById(int Id)
    {
        private Project Execute() => new(Id);
    }
}

public sealed record Project(int Id);
```

The static import makes `GetById` available as a method group. C# chooses the ASP.NET Core overload for it:

```csharp
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using static ProjectTracker.ProjectsExtensions;

namespace ProjectTracker;

public static class ProjectRoutes
{
    public static void Map(IEndpointRouteBuilder app)
        => app.MapGet("/projects/{id:int}", GetById);
}
```

Use a lambda so C# can infer the value and error types from the step:

```csharp
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace ProjectTracker;

public static class ProjectRoutes
{
    public static void Map(IEndpointRouteBuilder app)
        => app.MapGet("/projects/{id:int}", (int id) => Projects.GetById(id));
}
```

Suppose the method group refers to `Handlers.Read`, which declares `[Authorize]`. Repeat the attributes and default values of `Handlers.Read` on the lambda. Omitting `[Authorize]` can make a protected endpoint public.

## The handler has more than eight parameters

Group related inputs in one type and annotate that parameter with `[AsParameters]`. A Foam handler can have up to eight parameters.

## The handler has a different delegate shape

Pass the lambda directly to the mapping call, without casting it to `Delegate` or calling `EndpointRouteBuilderExtensions` explicitly. If the lambda explicitly names its return type, omit that type so C# can infer the Foam overload from the returned step. Return a step, not a nullable step struct.

# Related

- [FOAM410: Guarded step outside of a composition](./foam410.md): the handler returns a step whose conditions have not been established.
- [FOAM609: Endpoint parameter not supported under Native AOT](./foam609.md): the call selects Foam, but a parameter cannot be bound in a Native AOT application.
