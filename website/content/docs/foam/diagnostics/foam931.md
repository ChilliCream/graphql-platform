---
title: "FOAM931"
metaTitle: "FOAM931: Missing HTTP error response - Foam"
description: "Missing HTTP error response: what this Foam runtime error means and how to fix it."
---

**Missing HTTP error response.** A minimal API endpoint returns a Foam step with a declared error that no `MapError` covers.

# What you saw

```text wrap
[FOAM931] Endpoints have no response for errors of their steps. 'DELETE /products/{id:int}' has no MapError for 'Catalog.AccessDenied' and 'Catalog.ProductChanged'. 'GET /products/{id:int}' has no MapError for 'Catalog.ProductNotFound'. Call 'MapError((AccessDenied error) => ...)' on the app, the route group or the route. See https://chillicream.com/docs/foam/diagnostics/foam931 or docs/diagnostics/foam931.md in the Foam package.
```

# Why it fires

Foam checks the errors declared by each generated step returned by an endpoint handler, even if a request has not triggered the error. Each error needs a mapping on the endpoint, an enclosing route group, or the app. A mapping for a base type or interface also covers its derived types. The nearest mapping wins.

The check runs as the app builds its pipeline, before the server listens. If you map Foam endpoints only on route groups or only through `UseEndpoints` in a `Map` branch or a host without `WebApplication`, the check runs just after the server starts. On failure it logs FOAM931 as critical and stops the app with exit code 1. A `MapError` on the app or a step endpoint mapped directly to the app that declares errors enables the earlier check for every group.

A hand-written `IStep<T, TError>` is not checked at startup and raises FOAM931 on a request that fails without a mapping. An endpoint added after startup can also raise FOAM931 on a request that fails without a mapping.

# How to fix it

Call `MapError` for each error named in the message. Choose the application for a shared response, a route group for a response shared by its routes, or a single route to override it there.

```csharp
app.MapError((ProductNotFound error) => TypedResults.NotFound(error));

var products = app.MapGroup("/products");
products.MapError((AccessDenied error) => TypedResults.Json(error, statusCode: 403));
products.MapGet("/{id:int}", (int id) => GetProductById(id));
products.MapDelete("/{id:int}", (int id) => DeleteProduct(id))
    .MapError((ProductChanged error) => TypedResults.Conflict(error));
```
