---
title: "FOAM904"
metaTitle: "FOAM904: Missing service - Foam"
description: "Missing service: what this Foam runtime error means and how to fix it."
---

**Missing service.** This is a runtime error. Foam throws it while your code runs.

# What you saw

The first example throws an `InvalidOperationException` with this message. Type names use C# syntax.

```text wrap
[FOAM904] Step 'CountProjects' at 'Program.cs(8,25)': Cannot resolve service 'IProjectCatalog'. The current context has no service of that type. Register 'IProjectCatalog' and pass its service provider to 'StepExecutor'. See https://chillicream.com/docs/foam/diagnostics/foam904 or docs/diagnostics/foam904.md in the Foam package.
```

# Why it fires

Foam resolves service parameters on a generated step's `Execute` method and handwritten `StepContext.Get<T>()` calls through the current `StepContext` service provider. A required lookup throws if the context has no provider or the provider does not return an instance assignable to the requested type.

# How to fix it

Run each example separately as `Program.cs` in a console project that references Foam and its generator. For the examples that use `ServiceCollection`, also reference `Microsoft.Extensions.DependencyInjection`.

## A generated step runs without a service provider

`CountProjects` needs an `IProjectCatalog`. The default context has no provider, so Foam cannot supply the parameter. The message shows the step type and the location of its `Execute` declaration, not the call site in a composition.

```csharp
using Foam;
using static Steps;

await new StepExecutor().ExecuteAsync(CountProjects());
[Step]
public sealed partial record CountProjects
{
    private Result<int> Execute(IProjectCatalog catalog) => Flow.Ok(catalog.Count);
}

public interface IProjectCatalog
{
    int Count { get; }
}
```

Register `IProjectCatalog` and pass the resulting provider to `StepExecutor`:

```csharp
using System;
using Foam;
using Microsoft.Extensions.DependencyInjection;
using static Steps;

using var services = new ServiceCollection()
    .AddSingleton<IProjectCatalog, InMemoryProjectCatalog>()
    .BuildServiceProvider();
var result = await new StepExecutor(services).ExecuteAsync(CountProjects());
Console.WriteLine(result.Value);

[Step]
public sealed partial record CountProjects
{
    private Result<int> Execute(IProjectCatalog catalog) => Flow.Ok(catalog.Count);
}

public interface IProjectCatalog
{
    int Count { get; }
}

public sealed record InMemoryProjectCatalog : IProjectCatalog
{
    public int Count => 1;
}
```

## A handwritten lookup asks for an unregistered service type

The provider registers `InMemoryProjectCatalog` under its own type, not under `IProjectCatalog`. `Get<IProjectCatalog>()` throws the same diagnostic code, but a handwritten lookup does not report the step or location, even inside a step.

```csharp
using System;
using Foam;
using Microsoft.Extensions.DependencyInjection;

using var services = new ServiceCollection()
    .AddSingleton<InMemoryProjectCatalog>()
    .BuildServiceProvider();
var context = StepRuntime.Default.CreateContext(services);
Console.WriteLine(context.Get<IProjectCatalog>().Count);

public interface IProjectCatalog
{
    int Count { get; }
}

public sealed record InMemoryProjectCatalog : IProjectCatalog
{
    public int Count => 1;
}
```

Register the implementation under the interface requested by the lookup:

```csharp
using System;
using Foam;
using Microsoft.Extensions.DependencyInjection;

using var services = new ServiceCollection()
    .AddSingleton<IProjectCatalog, InMemoryProjectCatalog>()
    .BuildServiceProvider();
var context = StepRuntime.Default.CreateContext(services);
Console.WriteLine(context.Get<IProjectCatalog>().Count);

public interface IProjectCatalog
{
    int Count { get; }
}

public sealed record InMemoryProjectCatalog : IProjectCatalog
{
    public int Count => 1;
}
```

# Related

- [Check registrations when the application starts](../running-steps.md#check-services-at-startup): find a missing service of a step's `Execute` parameters when the host starts, before any step runs.
- [FOAM905: Missing scoped resource](./foam905.md): a scoped resource comes from an enclosing `Provide`, not the service provider.
- [Supply dependencies at execution time](../running-steps.md#run-a-step-in-a-script-or-a-test): pass the current service provider to `StepExecutor`.
