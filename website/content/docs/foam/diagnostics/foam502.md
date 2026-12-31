---
title: "FOAM502"
metaTitle: "FOAM502: Missing scoped resource - Foam"
description: "Missing scoped resource: what this Foam build error means and how to fix it."
---

**Missing scoped resource.** This is a build error.

# What you saw

```text wrap
'ReadTitle' requires scoped resource 'ProjectCatalog'. The region 'around Projects.ReadTitle()' supplies 'none'. Supply a 'ProjectCatalog' inside 'FindTitle.Execute' with 'Flow.Provide(Projects.ReadTitle(), (global::ProjectTracker.ProjectCatalog)resource)'. Replace 'resource' with the actual value. Do not supply it only to a sibling branch. See https://chillicream.com/docs/foam/diagnostics/foam502 or docs/diagnostics/foam502.md in the Foam package.
```

# Why it fires

A required `[Scoped]` parameter is supplied only by a scope that provides the exact requested type while the step runs. A regular composition can pass an unmet requirement on to its caller. Mocha dispatch supplies no Foam scoped resources, so Foam cannot let a message depend on a resource it does not supply itself.

# How to fix it

Add these declarations to a project that references Foam and `Mocha.Mediator`. Try each version of `FindTitle` separately.

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record ProjectCatalog(string Title);

public static partial class Projects
{
    [Step]
    public sealed partial record ReadTitle
    {
        private Result<string> Execute([Scoped] ProjectCatalog catalog) => Ok(catalog.Title);
    }
}
```

## A message calls a step without providing its resource

The query calls `Projects.ReadTitle` with no `ProjectCatalog` in scope.

```csharp
using Foam;
using Mocha.Mediator;

namespace ProjectTracker;

[Step]
public sealed partial record FindTitle : IQuery<string>
{
    private IStep<string> Execute() => Projects.ReadTitle();
}
```

Put the call inside `Provide` in the query's `Execute`.

```csharp
using Foam;
using Mocha.Mediator;
using static Foam.Flow;

namespace ProjectTracker;

[Step]
public sealed partial record FindTitle : IQuery<string>
{
    private IStep<string> Execute() => Provide(Projects.ReadTitle(), new ProjectCatalog("Draft"));
}
```

## The scope provides the wrong type

The runtime value is a `ProjectCatalog`, but this call supplies it as `object`. The diagnostic lists `System.Object` as the supplied type.

```csharp
using Foam;
using Mocha.Mediator;
using static Foam.Flow;

namespace ProjectTracker;

[Step]
public sealed partial record FindTitle : IQuery<string>
{
    private IStep<string> Execute() => Provide<string, object>(Projects.ReadTitle(), new ProjectCatalog("Draft"));
}
```

Use the requested type as the resource type. Here `Provide` infers `ProjectCatalog` from its argument.

```csharp
using Foam;
using Mocha.Mediator;
using static Foam.Flow;

namespace ProjectTracker;

[Step]
public sealed partial record FindTitle : IQuery<string>
{
    private IStep<string> Execute() => Provide(Projects.ReadTitle(), new ProjectCatalog("Draft"));
}
```

## The resource's scope ends before the call

`Provide` covers its child, not a `Then` attached after it. In this example only the first read is in scope.

```csharp
using Foam;
using Mocha.Mediator;
using static Foam.Flow;

namespace ProjectTracker;

[Step]
public sealed partial record FindTitle : IQuery<string>
{
    private IStep<string> Execute() => Provide(Projects.ReadTitle(), new ProjectCatalog("Draft")).Then(_ => Projects.ReadTitle());
}
```

Wrap the whole chain so the scope covers both reads. The same rule applies to `Finally`: if the cleanup needs the resource, put the `Finally` inside the scope too.

```csharp
using Foam;
using Mocha.Mediator;
using static Foam.Flow;

namespace ProjectTracker;

[Step]
public sealed partial record FindTitle : IQuery<string>
{
    private IStep<string> Execute() => Provide(Projects.ReadTitle().Then(_ => Projects.ReadTitle()), new ProjectCatalog("Draft"));
}
```

## The message itself requests a scoped resource

This query is a leaf with a required `[Scoped]` parameter. Foam reports the error on the query's name because Mocha cannot supply the resource when it dispatches the query.

```csharp
using Foam;
using Mocha.Mediator;
using static Foam.Flow;

namespace ProjectTracker;

[Step]
public sealed partial record FindTitle : IQuery<string>
{
    private Result<string> Execute([Scoped] ProjectCatalog catalog) => Ok(catalog.Title);
}
```

```text wrap
'FindTitle' requires scoped resource 'ProjectTracker.ProjectCatalog'. The region 'Mocha dispatch' supplies 'none'. Supply a 'ProjectTracker.ProjectCatalog' inside 'FindTitle.Execute' with 'Flow.Provide(work, (global::ProjectTracker.ProjectCatalog)resource)'. Replace 'resource' with the actual value. Do not supply it only to a sibling branch. See https://chillicream.com/docs/foam/diagnostics/foam502 or docs/diagnostics/foam502.md in the Foam package.
```

Move the scoped parameter to an inner step such as `Projects.ReadTitle`. The query supplies the resource and runs that step inside the scope.

```csharp
using Foam;
using Mocha.Mediator;
using static Foam.Flow;

namespace ProjectTracker;

[Step]
public sealed partial record FindTitle : IQuery<string>
{
    private IStep<string> Execute() => Provide(Projects.ReadTitle(), new ProjectCatalog("Draft"));
}
```

# What not to do

Do not provide the resource only to a sibling branch or rely on a scope around the external Mocha dispatch. Neither supplies the resource to the call that needs it. Do not make `[Scoped]` nullable unless the step can work without the resource: a nullable parameter can receive `null` when no scope provides its type.

# Related

- [FOAM501: Missing enclosing scope](./foam501.md): a step declares with `[Requires<T>]` that its calls must be inside a scope.
- [FOAM504: Missing resource release](./foam504.md): `Using` needs a way to release its resource.
- [FOAM603: Message entry precondition](./foam603.md): establish entry facts inside the message step.
- [Manage resources](../resources/index.md#using): use `Provide` to supply a resource and `Using` to manage its lifetime.
