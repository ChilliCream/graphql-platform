---
title: "FOAM922"
metaTitle: "FOAM922: Unverified plan services - Foam"
description: "Unverified plan services: what this Foam runtime error means and how to fix it."
---

**Unverified plan services.** This is a runtime error. Foam throws it while your code runs.

# What you saw

```text wrap
[FOAM922] Cannot verify the plan's service registrations. The provider supplies no 'IServiceProviderIsService' probe. Use a provider that supports checking registrations without resolving services. See https://chillicream.com/docs/foam/diagnostics/foam922 or docs/diagnostics/foam922.md in the Foam package.
```

# Why it fires

`plan.Validate(services)` checks the service registrations declared by the plan and its linked callees without running steps or resolving their required services. Calling `ThrowIfInvalid()` on the result throws one `InvalidOperationException` if the provider cannot check registrations, a declared service is missing, or Foam cannot verify a call's requirements. The check is strict: a plan may still run even if validation reports an unchecked call.

# How to fix it

The examples use the `Foam` and `Microsoft.Extensions.DependencyInjection` packages in a .NET 11 console project. The direct plan runs and hand-written steps on this page use an API that is still [planned](../execution-plans.md).

## The provider cannot check registrations

This provider has no `IServiceProviderIsService` probe, so validation is unavailable even for a plan with no service requirements.

```csharp
using System;
using Foam;

ReadOne.Plan.Validate(new NoProbe()).ThrowIfInvalid();

[Step]
public sealed partial record ReadOne
{
    private int Execute() => 1;
}

sealed class NoProbe : IServiceProvider
{
    public object? GetService(Type serviceType) => null;
}
```

Use a provider that implements `IServiceProviderIsService` or supplies it through `GetService`. The provider from `BuildServiceProvider()` supplies a probe. The corrected example prints `Registrations verified.`

```csharp
using System;
using Foam;
using Microsoft.Extensions.DependencyInjection;

using var services = new ServiceCollection().BuildServiceProvider();
ReadOne.Plan.Validate(services).ThrowIfInvalid();
Console.WriteLine("Registrations verified.");

[Step]
public sealed partial record ReadOne
{
    private int Execute() => 1;
}
```

## A declared service is not registered

The provider supports validation, but it has no registration for `Catalog`. Foam reports the missing service type and the site that needs it. For a step that a composition calls, also one of another project or package, that site is the call, while the runtime [FOAM904](./foam904.md) error reports the leaf's `Execute` declaration.

```csharp
using Foam;
using Microsoft.Extensions.DependencyInjection;

using var services = new ServiceCollection().BuildServiceProvider();
CountItems.Plan.Validate(services).ThrowIfInvalid();

[Step]
public sealed partial record CountItems
{
    private int Execute(Catalog catalog) => catalog.ItemCount;
}

public sealed record Catalog(int ItemCount);
```

`ThrowIfInvalid()` throws:

```text wrap
[FOAM922] Cannot verify the plan's service registrations. No service of type 'Catalog' is registered for 'CountItems' at Program.cs(10,17). Register missing service types and expose the plans or service contracts of unchecked calls. See https://chillicream.com/docs/foam/diagnostics/foam922 or docs/diagnostics/foam922.md in the Foam package.
```

Register the exact type required by the step. The corrected example verifies the registrations, then runs the step with the same provider and prints `3`.

```csharp
using System;
using Foam;
using Microsoft.Extensions.DependencyInjection;
using static Steps;

using var services = new ServiceCollection()
    .AddSingleton(new Catalog(3))
    .BuildServiceProvider();
CountItems.Plan.Validate(services).ThrowIfInvalid();
var result = await new StepExecutor(services).ExecuteAsync(CountItems());
Console.WriteLine(result.Value);

[Step]
public sealed partial record CountItems
{
    private int Execute(Catalog catalog) => catalog.ItemCount;
}

public sealed record Catalog(int ItemCount);
```

## Foam cannot check a call's requirements

This handwritten call exposes neither a linked plan nor a service contract. `Refresh` happens not to use any services, so running the plan succeeds and prints `1`, but validation still throws FOAM922.

```csharp
using System;
using System.Threading.Tasks;
using Foam;
using Microsoft.Extensions.DependencyInjection;

using var services = new ServiceCollection().BuildServiceProvider();
var call = PlanNode.CallAsync<Refresh, Refresh, int>(static (ref root, _) => root);
var plan = new Plan<Refresh, int>(call);
Console.WriteLine((await StepRuntime.Default.RunAsync(plan, new Refresh(), default)).Value);
plan.Validate(services).ThrowIfInvalid();

sealed record Refresh : IStep<int>
{
    private static readonly Plan<Refresh, int> s_plan = new(
        PlanNode.LeafAsync<Refresh, int>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private ValueTask<Result<int>> Execute() => new(Flow.Ok(1));
}
```

`ThrowIfInvalid()` throws:

```text wrap
[FOAM922] Cannot verify the plan's service registrations. The service requirements of 'Refresh' at an unknown location are not fully declared. Register missing service types and expose the plans or service contracts of unchecked calls. See https://chillicream.com/docs/foam/diagnostics/foam922 or docs/diagnostics/foam922.md in the Foam package.
```

Expose a linked plan or supply a complete service contract. Use `CallContract.Empty` only when the call has no service requirements. The corrected example verifies the registrations and prints `1`.

```csharp
using System;
using System.Threading.Tasks;
using Foam;
using Microsoft.Extensions.DependencyInjection;

using var services = new ServiceCollection().BuildServiceProvider();
var call = PlanNode.CallAsync<Refresh, Refresh, int>(static (ref root, _) => root, contract: CallContract.Empty);
var plan = new Plan<Refresh, int>(call);
plan.Validate(services).ThrowIfInvalid();
Console.WriteLine((await StepRuntime.Default.RunAsync(plan, new Refresh(), default)).Value);

sealed record Refresh : IStep<int>
{
    private static readonly Plan<Refresh, int> s_plan = new(
        PlanNode.LeafAsync<Refresh, int>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private ValueTask<Result<int>> Execute() => new(Flow.Ok(1));
}
```

A call also stays unchecked when its contract is incomplete, as for a leaf that takes a `StepContext`, because Foam cannot see which services the leaf gets from it. Declare the services as `Execute` parameters instead where you can.

Wrapper child dispatch is unchecked when the calling plan does not expose the child or Foam cannot verify that the wrapper forwards it, as with an imported handwritten wrapper whose contract declares the child. Foam checks through `Retry`, `Timeout` and generated wrappers when the calling plan exposes the child, so prefer those where possible. If the calling plan exposes a child but Foam cannot verify that the wrapper forwards it, validation checks that child as if it runs, so a missing service can be reported for a child the wrapper never runs. A wrapper's plan on its own cannot inspect the child supplied at runtime. Replacing a wrapper call's factory also leaves its child dispatch unchecked, including a rewrite with `CallNode.Update(create, reads)` and a new factory, such as the call recorders in `Foam.Testing`. Foam still checks any recorded services, so a single exception can report both missing registrations and unchecked calls.

# What not to do

Do not pass `CallContract.Empty` to a call whose step uses services, and do not write `[GeneratedCode("Foam", "1")]` by hand on a factory. Validation trusts both, so it passes, and the missing service raises [FOAM904](./foam904.md) when the step runs.

# Related

- [FOAM904: Missing service](./foam904.md): a required service could not be resolved while running a step.
- [FOAM928: Missing services at startup](./foam928.md): the check of the application's steps with `ValidateOnStart()` found missing services.
