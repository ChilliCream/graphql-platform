---
title: "FOAM108"
metaTitle: "FOAM108: Reserved step type name - Foam"
description: "Reserved step type name: what this Foam build error means and how to fix it."
---

**Reserved step type name.** This is a build error.

# What you saw

```text wrap
'ClientsExtensions' has the name of the class that Foam generates for the group 'Clients'. Rename 'ClientsExtensions'. See https://chillicream.com/docs/foam/diagnostics/foam108 or docs/diagnostics/foam108.md in the Foam package.
```

# Why it fires

A grouped step uses a factory class named after its group, such as `ClientsExtensions`. For nested groups, Foam joins the names with underscores, as in `Clients_WriteExtensions`. A grouped wrapper whose first input is a step also gets a chained extension in a class such as `Clients_WriteStepExtensions`.

# How to fix it

Rename the conflicting type and update references to it. If you rename a step, update its factory calls too. If the step declaration also has an invalid shape, renaming can reveal [FOAM101](./foam101.md).

## A type has the name of a generated factory class

Here, `ClientsExtensions` has the name Foam needs for the factories of `Clients`:

```csharp
using Foam;

internal static class ClientsExtensions;

public static partial class Clients
{
    [Step]
    public sealed partial record Find(int Id)
    {
        private int Execute() => Id;
    }
}
```

A type with that name in the same namespace conflicts with the generated class unless it is a `static partial` class. Rename the conflicting type so Foam can generate the factories for `Clients`.

```csharp
using Foam;

internal static class ClientFormatting;

public static partial class Clients
{
    [Step]
    public sealed partial record Find(int Id)
    {
        private int Execute() => Id;
    }
}

[Step]
public sealed partial record ReadClient(int Id)
{
    private IStep<int> Execute() => Clients.Find(Id);
}
```

## Two groups generate the same factory

```text wrap
Step groups 'Shop.A_B' and 'Shop.A.B' generate the same 'Find' factory in 'Shop.A_BExtensions'. Rename one of the step groups. See https://chillicream.com/docs/foam/diagnostics/foam108 or docs/diagnostics/foam108.md in the Foam package.
```

Foam joins nested group names with underscores. If `A_B` and `A.B` both declare `Find` with the same inputs, their generated methods have the same signature. Rename one group and update its calls.

# Related

- [FOAM101: Invalid step record declaration](./foam101.md): the declaration has an unsupported shape.
- [FOAM107: Reserved step member name](./foam107.md): a member name is reserved, not the record name.
- [FOAM104: Non-positional step input storage](./foam104.md): an input bypasses the record's positional storage.
- [FOAM602: Multiple message interfaces](./foam602.md) and [FOAM603: Message entry precondition](./foam603.md): declaration errors for Mocha steps.
- [Your first Foam step](../first-step.md): declare a leaf and call its generated factory.
