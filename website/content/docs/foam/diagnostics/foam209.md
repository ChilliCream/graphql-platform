---
title: "FOAM209"
metaTitle: "FOAM209: Execute is not private - Foam"
description: "Execute is not private: what this Foam build error means and how to fix it."
---

**Execute is not private.** This is a build error.

# What you saw

```text wrap
'LoadQuantity.Execute' is not private. It is declared 'public'. Declare it 'private'. See https://chillicream.com/docs/foam/diagnostics/foam209 or docs/diagnostics/foam209.md in the Foam package.
```

# Why it fires

A non-private `Execute` lets callers run the body of a `[Step]` record directly. That skips the plan, service resolution, and the cancellation check.

# How to fix it

## A step declares a public `Execute`

```csharp
using Foam;

[Step]
public sealed partial record LoadQuantity(int Requested)
{
    public int Execute() => Requested;
}
```

Change the accessibility to `private`, or apply **Make Execute private** when only the accessibility needs to change. The action is not offered for a `virtual`, `abstract`, or `override` method, because changing only its accessibility would break the inheritance contract. Move the polymorphic behavior into a separate method and have a private `Execute` delegate to it.

The action is also not offered when `Execute` implements an interface member, including a member with a default implementation. Making `Execute` private could break the contract or make interface calls use the default body instead. Keep Foam's `Execute` private and implement the interface member separately, for example with an explicit interface implementation. Have both methods call a shared helper if they need the same behavior.

If a caller invokes `Execute` directly, compose the step or run it through the Foam runtime instead.

```csharp
using Foam;

[Step]
public sealed partial record LoadQuantity(int Requested)
{
    private int Execute() => Requested;
}
```

# Related

- [FOAM207: Direct execution inside composition](./foam207.md)
- [Composition](../composition/index.md)
