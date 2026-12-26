---
title: "FOAM928"
metaTitle: "FOAM928: Missing services at startup - Foam"
description: "Missing services at startup: what this Foam runtime error means and how to fix it."
---

**Missing services at startup.** This is a runtime error. Foam throws it while your code runs.

# What you saw

```text wrap
[FOAM928] Services needed by the application's steps are not registered. No service of type 'IProjectCatalog' is registered for 'CountProjects' at Program.cs(14,17). Register the services before the host is built, or remove 'ValidateOnStart()' if this host does not run all of these steps. See https://chillicream.com/docs/foam/diagnostics/foam928 or docs/diagnostics/foam928.md in the Foam package.
```

# Why it fires

`services.AddFoam().ValidateOnStart()` checks, when the host starts, that the services declared by the application's steps are registered. Without the check a missing service raises [FOAM904](./foam904.md) when the first step that needs it runs. Every `Execute` parameter other than `StepContext`, `CancellationToken` and a `[Scoped]` resource is a required service, also one with a nullable type.

The application's steps are those of the project that calls `ValidateOnStart()` and of the projects it references, directly or indirectly. Packages and plain DLL references are libraries, so their unused steps do not fail the start. A project that the caller cannot see, because of `DisableTransitiveProjectReferences` or `PrivateAssets="all"` on a reference in between, is not checked. If several projects call `ValidateOnStart()`, their steps are combined.

One exception lists every missing service. For each service it names at most five steps and counts the others. The host fails to start before any hosted service starts.

The check also follows the calls that your compositions make into other projects and packages. It checks a generic step for the type arguments of the call, such as `ReadStore<Order>()`, and a step of a package that a composition calls directly or through a composition of that package. When a composition of the project that calls `ValidateOnStart()` calls such a step directly, the exception names that call, not the declaration of the step.

Foam cannot check these, and a missing service raises FOAM904 when the step runs:

- A generic step that no composition closes, for example one that only application code runs.
- What a step gets through its `StepContext` parameter, such as `context.Get<Clock>()` or the steps that it runs with `context.InvokeAsync(step)`. The other parameters of the step are checked.
- A handwritten call without a service contract, see [FOAM922](./foam922.md).

# How to fix it

The examples use the `Foam` and `Microsoft.Extensions.Hosting` packages in a .NET 11 console project.

## A step needs a service that is not registered

`CountProjects` needs `IProjectCatalog`, and nothing registers it.

```csharp
using Foam;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddFoam().ValidateOnStart();

using var host = builder.Build();
await host.StartAsync();

[Step]
public sealed partial record CountProjects
{
    private int Execute(IProjectCatalog catalog) => catalog.Count;
}

public interface IProjectCatalog
{
    int Count { get; }
}
```

Register the exact type that the step needs before the host is built. The order of the registration and the `ValidateOnStart()` call does not matter. The corrected example prints `Started.`

```csharp
using System;
using Foam;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddFoam().ValidateOnStart();
builder.Services.AddSingleton<IProjectCatalog>(new ProjectCatalog());

using var host = builder.Build();
await host.StartAsync();
Console.WriteLine("Started.");
await host.StopAsync();

[Step]
public sealed partial record CountProjects
{
    private int Execute(IProjectCatalog catalog) => catalog.Count;
}

public interface IProjectCatalog
{
    int Count { get; }
}

public sealed class ProjectCatalog : IProjectCatalog
{
    public int Count => 3;
}
```

If the host never runs the step that needs the service, as when two hosts share a project, remove `ValidateOnStart()` from that host.

# What not to do

Do not register a factory that returns `null` or throws only to pass the check. The check looks at registrations and never resolves a service, so it passes, and the step fails when it runs.

# Related

- [FOAM904: Missing service](./foam904.md): a required service could not be resolved while running a step.
- [FOAM922: Unverified plan services](./foam922.md): the check of one plan with `Plan.Validate`.
- [FOAM929: Unavailable startup check](./foam929.md): the check could not run.
