---
title: "FOAM609"
metaTitle: "FOAM609: Endpoint parameter not supported under Native AOT - Foam"
description: "Find route handler parameters that cannot be bound in a Native AOT application."
---

FOAM609 warns about parameters that ASP.NET Core cannot reliably bind in a Foam endpoint under Native AOT. It appears only when Native AOT analysis is enabled for the build, such as when you set `<PublishAot>true</PublishAot>`.

# What you saw

```text wrap
'MapGet' cannot bind 'key' in a Native AOT application. 'ProjectKey' is a struct with 'BindAsync', and this endpoint answers 500 there. Make 'ProjectKey' a class. See https://chillicream.com/docs/foam/diagnostics/foam609 or docs/diagnostics/foam609.md in the Foam package.
```

# Why it fires

Foam generates code to preserve the members that ASP.NET Core calls by reflection. Some binders still cannot run under Native AOT, and Foam cannot preserve members of types it cannot name in generated code.

# How to fix it

## A struct provides BindAsync or parameter metadata

In a Native AOT application, a struct with `BindAsync` makes that endpoint respond with HTTP 500. A struct that implements `IEndpointParameterMetadataProvider` makes every endpoint of the application respond with HTTP 500. Change the struct to a class.

```csharp
using Foam;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace ProjectTracker;

public static class ProjectRoutes
{
    public static void Map(IEndpointRouteBuilder app)
        => app.MapGet("/projects", (ProjectKey key) => Projects.GetById(key.Id));
}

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

In this example, the endpoint cannot call the struct's binder under Native AOT:

```csharp
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

namespace ProjectTracker;

public readonly record struct ProjectKey(int Id)
{
    public static ValueTask<ProjectKey> BindAsync(HttpContext context)
        => new(new ProjectKey(int.Parse(context.Request.Query["id"].ToString())));
}
```

Keep the same binder on a class:

```csharp
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

namespace ProjectTracker;

public sealed record ProjectKey(int Id)
{
    public static ValueTask<ProjectKey> BindAsync(HttpContext context)
        => new(new ProjectKey(int.Parse(context.Request.Query["id"].ToString())));
}
```

## A parameter takes a whole form model

An object bound with `[FromForm]` can cause every endpoint of the Native AOT application to respond with HTTP 500. Take the values as separate parameters instead. Single values such as strings and integers, and files bound as `IFormFile`, are supported.

## The parameter type cannot be named in generated code

Use a concrete type that is at least internal when ASP.NET Core needs to call a binder. A type parameter, private type, or file-local type can prevent Foam from preserving the binder. For a property of an `[AsParameters]` type, the diagnostic includes the property name.

## The handler is stored outside the call

If you pass a delegate variable, Foam cannot see the original parameter declarations and cannot preserve their binders. Put the lambda directly in the route mapping call.

## The binder declares a trimming or Native AOT requirement

A `BindAsync` or `TryParse` method, or the constructor of an `[AsParameters]` type, can declare `[RequiresUnreferencedCode]` or `[RequiresDynamicCode]`. Preserving the method does not make it safe to call. Use a binder or constructor that works without the members the trimmer removed and without runtime code generation.

# Related

- [FOAM605: Step not run by the endpoint](./foam605.md): the handler selects an ASP.NET Core overload instead of the Foam overload.
