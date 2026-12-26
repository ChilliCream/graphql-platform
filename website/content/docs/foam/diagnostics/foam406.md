---
title: "FOAM406"
metaTitle: "FOAM406: Unknown type parameter name - Foam"
description: "Unknown type parameter name: what this Foam build error means and how to fix it."
---

**Unknown type parameter name.** This is a build error.

# What you saw

```text wrap
'Audit' names the condition 'TProf', but it has no type parameter with this name. Write 'nameof(TProof)'. See https://chillicream.com/docs/foam/diagnostics/foam406 or docs/diagnostics/foam406.md in the Foam package.
```

# Why it fires

`[Requires<T>]` and `[Proves<T>]` take the condition as a type argument. C# does not accept a type parameter there, so a generic step gives the name of its type parameter instead, as in `[Requires(nameof(TProof))]`. Each call then decides the condition: `Audit<Writable>(project)` requires `Writable`.

The error means that the step has no type parameter with the given name, so no call could decide the condition.

# How to fix it

## The name has a typo

The type parameter is called `TProof`, but the attribute names `TProf`:

```csharp
using System.Collections.Generic;
using Foam;

namespace Projects;

public sealed record Project(int Id);

public sealed class AuditLog
{
    public List<string> Entries { get; } = [];
}

[Step]
public readonly partial record struct Audit<TProof>([Requires("TProf")] Project Project)
{
    private void Execute(AuditLog log) => log.Entries.Add($"{typeof(TProof).Name} {Project.Id}");
}
```

Write the name with `nameof`, so that C# finds a typo and renaming the type parameter also changes the attribute:

```csharp
using System.Collections.Generic;
using Foam;

namespace Projects;

public sealed record Project(int Id);

public sealed class AuditLog
{
    public List<string> Entries { get; } = [];
}

[Step]
public readonly partial record struct Audit<TProof>([Requires(nameof(TProof))] Project Project)
{
    private void Execute(AuditLog log) => log.Entries.Add($"{typeof(TProof).Name} {Project.Id}");
}
```

## The name is the condition itself

`Rename` always requires `Writable`, which is a class and not a type parameter:

```csharp
using Foam;

namespace Projects;

public sealed record Project(int Id, string Name);
public sealed class Writable;

[Step]
public readonly partial record struct Rename([Requires(nameof(Writable))] Project Project, string Name)
{
    private Project Execute() => Project with { Name = Name };
}
```

Write the class as a type argument:

```csharp
using Foam;

namespace Projects;

public sealed record Project(int Id, string Name);
public sealed class Writable;

[Step]
public readonly partial record struct Rename([Requires<Writable>] Project Project, string Name)
{
    private Project Execute() => Project with { Name = Name };
}
```

# Related

- [FOAM405: Attribute for the other kind of step](./foam405.md): a leaf declares `Ensures`, or a composition declares `Proves`.
- [FOAM407: Open condition type](./foam407.md): the call does not decide the condition.
- [Use one check for many conditions](../conditions/index.md#use-one-check-for-many-conditions).
