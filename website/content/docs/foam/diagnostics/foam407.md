---
title: "FOAM407"
metaTitle: "FOAM407: Open condition type - Foam"
description: "Open condition type: what this Foam build error means and how to fix it."
---

**Open condition type.** This is a build error.

# What you saw

```text wrap
'Operators.Audit<TProof>(Project)' leaves the condition 'TProof' of 'Audit' open. Write a concrete type for 'TProof'. See https://chillicream.com/docs/foam/diagnostics/foam407 or docs/diagnostics/foam407.md in the Foam package.
```

# Why it fires

A step with `[Requires(nameof(TProof))]` or `[Proves(nameof(TProof))]` leaves the condition to its callers. The call decides it with a type argument, as in `Operators.Audit<Writable>(project)`.

The error means that Foam does not know the condition after the call. This happens when a generic step passes on its own type parameter. The condition would then depend on the callers of that step, and Foam does not track it that far. It also happens when the type argument is a type that generated code cannot name, such as a private nested class. In that case, make the type `internal` or `public`. If the condition is a `Requires`, a type that another source generator adds has the same effect, because Foam cannot see it. Declare that type in your own code.

The error also appears when Foam cannot infer the type argument, as in `Operators.Audit(project)`. No input of `Operators.Audit` has the type `TProof`, so nothing decides it. [FOAM206](./foam206.md) appears next to this error, and writing the type argument fixes both.

Foam ignores the condition of such a call, so the call proves nothing for the steps after it.

# How to fix it

`Audited` passes its own `TProof` on to `Operators.Audit`:

```csharp
using System.Collections.Generic;
using Foam;

namespace Projects;

public sealed record Project(int Id);
public sealed class Writable;

public sealed class AuditLog
{
    public List<string> Entries { get; } = [];
}

public static partial class Operators
{
    [Step]
    public readonly partial record struct Audit<TProof>([Requires(nameof(TProof))] Project Project)
    {
        private void Execute(AuditLog log) => log.Entries.Add($"{typeof(TProof).Name} {Project.Id}");
    }
}

[Step]
public sealed partial record Audited<T, TProof>(IStep<T> Next, Project Project)
{
    private IStep<T> Execute() => Operators.Audit<TProof>(Project).Then(Next);
}
```

Write the condition as a concrete type. `AuditedWrite` calls `Audit<Writable>`, so it also has to require `Writable` for the project it receives:

```csharp
using System.Collections.Generic;
using Foam;

namespace Projects;

public sealed record Project(int Id);
public sealed class Writable;

public sealed class AuditLog
{
    public List<string> Entries { get; } = [];
}

public static partial class Operators
{
    [Step]
    public readonly partial record struct Audit<TProof>([Requires(nameof(TProof))] Project Project)
    {
        private void Execute(AuditLog log) => log.Entries.Add($"{typeof(TProof).Name} {Project.Id}");
    }
}

[Step]
public sealed partial record AuditedWrite<T>(IStep<T> Next, [Requires<Writable>] Project Project)
{
    private IStep<T> Execute() => Operators.Audit<Writable>(Project).Then(Next);
}
```

If you need the wrapper for several conditions, write one for each condition.

# Related

- [FOAM206: Unexpected operation binding](./foam206.md): Foam cannot infer the type arguments of a call.
- [FOAM401: Missing input condition](./foam401.md): a call requires a condition that is missing on the supplied value.
- [FOAM406: Unknown type parameter name](./foam406.md): a condition names a type parameter that the step does not have.
- [Use one check for many conditions](../conditions/index.md#use-one-check-for-many-conditions).
