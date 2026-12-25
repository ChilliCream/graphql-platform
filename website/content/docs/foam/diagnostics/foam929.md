---
title: "FOAM929"
metaTitle: "FOAM929: Unavailable startup check - Foam"
description: "Unavailable startup check: what this Foam runtime error means and how to fix it."
---

**Unavailable startup check.** This is a runtime error. Foam throws it while your code runs.

# What you saw

```text wrap
[FOAM929] Cannot check the application's steps at startup. No assembly that calls 'ValidateOnStart' supplied its steps. Build the project that calls 'ValidateOnStart' with the Foam source generator, or remove 'ValidateOnStart()'. See https://chillicream.com/docs/foam/diagnostics/foam929 or docs/diagnostics/foam929.md in the Foam package.
```

# Why it fires

`ValidateOnStart()` asks for a check of the application's steps when the host starts. Foam cannot run it without the list of steps, which the Foam source generator supplies, or without a provider that can tell whether a service is registered. The host fails to start instead of passing a check that did not run.

# How to fix it

The examples use the `Foam` and `Microsoft.Extensions.Hosting` packages in a .NET 11 console project.

## No assembly supplied its steps

The generated `ValidateOnStart()` of the calling project passes its steps and those of the projects it references to the library. [FOAM928](./foam928.md) names the steps that the check does not cover. A direct call to the library method, or a project built without the Foam source generator, passes none.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
FoamServiceCheckExtensions.ValidateOnStart(builder.Services.AddFoam());

using var host = builder.Build();
await host.StartAsync();
```

Call `ValidateOnStart()` on the builder in a project that the Foam source generator builds. The corrected example prints `Started.`

```csharp
using System;
using Foam;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddFoam().ValidateOnStart();

using var host = builder.Build();
await host.StartAsync();
Console.WriteLine("Started.");
await host.StopAsync();

[Step]
public sealed partial record ReadOne
{
    private int Execute() => 1;
}
```

## The provider cannot check registrations

The check needs a provider that implements `IServiceProviderIsService` or supplies it through `GetService`. The message is:

```text wrap
[FOAM929] Cannot check the application's steps at startup. The provider supplies no 'IServiceProviderIsService' probe. Use a provider that supports checking registrations without resolving services, or remove 'ValidateOnStart()'. See https://chillicream.com/docs/foam/diagnostics/foam929 or docs/diagnostics/foam929.md in the Foam package.
```

The default container of the .NET host supplies the probe. With another container, use a version of it that supplies the probe, or remove `ValidateOnStart()`.

# What not to do

Do not register your own `IServiceProviderIsService` that answers `true` for every type. The check then passes and reports nothing.

# Related

- [FOAM922: Unverified plan services](./foam922.md): the check of one plan with `Plan.Validate`.
- [FOAM928: Missing services at startup](./foam928.md): the check ran and found missing services.
