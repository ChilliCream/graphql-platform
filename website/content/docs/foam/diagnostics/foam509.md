---
title: "FOAM509"
metaTitle: "FOAM509: Unknown provided resource type - Foam"
description: "Unknown provided resource type: what this Foam build error means and how to fix it."
---

**Unknown provided resource type.** This is a build error.

# What you saw

```text wrap
'Projects.RunJob' supplies resource 'Provide' with no known type. 'Flow.Provide(Jobs.Read(), new { Id })' does not expose a concrete scoped resource type. Pass a value with the concrete resource type. Do not use dynamic for the resource. See https://chillicream.com/docs/foam/diagnostics/foam509 or docs/diagnostics/foam509.md in the Foam package.
```

The diagnostic points to the whole `Provide` call. It shows the resource reference name if Foam has one, or `Provide` otherwise.

# Why it fires

`Provide` makes a resource available to its child under a specific type. Foam must know that type when it builds the plan; otherwise, it cannot verify that the child gets the type it requests with `[Scoped]`.

# How to fix it

## The resource is an anonymous object

`Jobs.Read` requests a `ProjectScope`. An anonymous object with the same fields does not supply that type. Pass an instance of `ProjectScope` instead.

```csharp
using Foam;

namespace Projects;

public sealed record ProjectScope(int Id);

public static partial class Jobs
{
    [Step]
    public sealed partial record Read
    {
        private Result<int> Execute([Scoped] ProjectScope scope) => Flow.Ok(scope.Id);
    }
}

[Step]
public sealed partial record RunJob(int Id)
{
    private IStep<int> Execute() => Flow.Provide(Jobs.Read(), new { Id });
}
```

```csharp
using Foam;

namespace Projects;

public sealed record ProjectScope(int Id);

public static partial class Jobs
{
    [Step]
    public sealed partial record Read
    {
        private Result<int> Execute([Scoped] ProjectScope scope) => Flow.Ok(scope.Id);
    }
}

[Step]
public sealed partial record RunJob(int Id)
{
    private IStep<int> Execute() => Flow.Provide(Jobs.Read(), new ProjectScope(Id));
}
```

## The resource is a lambda or method group

If you intend to provide a delegate, specify its type. C# can infer a delegate from a lambda or method group, but Foam needs the resource type at the call site.

```csharp
using Foam;

namespace Projects;

public static partial class Jobs
{
    [Step]
    public sealed partial record Read
    {
        private Result<int> Execute() => Flow.Ok(1);
    }
}

[Step]
public sealed partial record RunJob(int Id)
{
    private IStep<int> Execute() => Flow.Provide(Jobs.Read(), () => Id);
}
```

```csharp
using System;
using Foam;

namespace Projects;

public static partial class Jobs
{
    [Step]
    public sealed partial record Read
    {
        private Result<int> Execute() => Flow.Ok(1);
    }
}

[Step]
public sealed partial record RunJob(int Id)
{
    private IStep<int> Execute() => Flow.Provide<int, Func<int>>(Jobs.Read(), () => Id);
}
```

The same edit works for a method group such as `GetProjectId`: pass it as `Func<int>`. If you meant to supply the method's result instead of the delegate, call it and pass `GetProjectId()`.

## The resource type is explicitly `dynamic`

`new ProjectScope(Id)` has a known type, but the second type argument tells Foam to use `dynamic` instead. Use `ProjectScope` as the second type argument, or omit both type arguments and let the value supply the type.

```csharp
using Foam;

namespace Projects;

public sealed record ProjectScope(int Id);

public static partial class Jobs
{
    [Step]
    public sealed partial record Read
    {
        private Result<int> Execute() => Flow.Ok(1);
    }
}

[Step]
public sealed partial record RunJob(int Id)
{
    private IStep<int> Execute() => Flow.Provide<int, dynamic>(Jobs.Read(), new ProjectScope(Id));
}
```

```csharp
using Foam;

namespace Projects;

public sealed record ProjectScope(int Id);

public static partial class Jobs
{
    [Step]
    public sealed partial record Read
    {
        private Result<int> Execute() => Flow.Ok(1);
    }
}

[Step]
public sealed partial record RunJob(int Id)
{
    private IStep<int> Execute() => Flow.Provide<int, ProjectScope>(Jobs.Read(), new ProjectScope(Id));
}
```

## The inline resource type depends on a type parameter

The list holds project IDs, so it does not need the wrapped child's result type `T`. Supply a `List<int>` instead. If the resource really depends on `T`, move `Provide` to a composition where the resource type is known.

```csharp
using System.Collections.Generic;
using Foam;

namespace Projects;

public static partial class Jobs
{
    [Step]
    public sealed partial record Audit
    {
        private Result<Unit> Execute() => Flow.Ok();
    }
}

[Step]
public sealed partial record AuditAfter<T>(IStep<T> Next)
{
    private IStep<T> Execute() => Next.Do(_ => Flow.Provide(Jobs.Audit(), new List<T>()));
}
```

```csharp
using System.Collections.Generic;
using Foam;

namespace Projects;

public static partial class Jobs
{
    [Step]
    public sealed partial record Audit
    {
        private Result<Unit> Execute() => Flow.Ok();
    }
}

[Step]
public sealed partial record AuditAfter<T>(IStep<T> Next)
{
    private IStep<T> Execute() => Next.Do(_ => Flow.Provide(Jobs.Audit(), new List<int>()));
}
```

## C# cannot resolve the argument's type either

An undeclared name such as `missingScope` also causes a C# name error. Correct the name or declare a typed input such as `ProjectScope Scope` and pass `Scope`. A bare `null` or `default` can also cause a C# type inference error. Pass the actual resource value, for example `new ProjectScope(Id)`, instead of a placeholder.

# What not to do

Do not use `dynamic` for the resource. Passing a `dynamic` expression can defer binding the whole `Provide` call to runtime and report different Foam errors. Give the expression the type the child requests before passing it to `Provide`.

# Related

- [FOAM502: Missing scoped resource](./foam502.md): the region does not supply the type the step requests.
- [FOAM510: Unsupported Using callback](./foam510.md) and [FOAM511: Unsupported cancellation handler](./foam511.md): related diagnostics for callback shape.
- [Scoped resources](../resources/transactions.md): supply a resource around the work that needs it.
