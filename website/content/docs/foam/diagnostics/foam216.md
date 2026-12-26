---
title: "FOAM216"
metaTitle: "FOAM216: Non-positional step constructor call - Foam"
description: "Non-positional step constructor call: what this Foam build error means and how to fix it."
---

**Non-positional step constructor call.** This is a build error.

# What you saw

```text wrap
'new Verify()' in 'Checks.RunCheck' uses the wrong constructor. C# selects 'Checks.Verify.Verify()', not positional constructor 'Checks.Verify.Verify(int)'. Call the positional constructor 'Checks.Verify.Verify(int)'. See https://chillicream.com/docs/foam/diagnostics/foam216 or docs/diagnostics/foam216.md in the Foam package.
```

# Why it fires

When a composition constructs a `[Step]` directly, C# must select the constructor from the record's positional parameter list. Foam uses that constructor to match call arguments to the step's inputs. If C# selects a different constructor, Foam cannot guarantee which values those inputs receive or apply the step's input conditions to them.

# How to fix it

## A record struct call skips the positional constructor

`new Verify()` selects the implicit parameterless constructor, so `Item` is `0`, not the declared default of `1`. This also happens when `Verify` is in a referenced assembly.

```csharp
using Foam;
using static Foam.Flow;

namespace Checks;

[Step]
public readonly partial record struct Verify(int Item = 1)
{
    private Result<int> Execute() => Ok(Item);
}

[Step]
public sealed partial record RunCheck
{
    private IStep<int> Execute() => new Verify();
}
```

Pass the intended value to the generated factory, or write `new Verify(1)` so C# selects the positional constructor. If the step comes from another namespace, import its factories with `using static Checks.Steps;`.

```csharp
using Foam;
using static Checks.Steps;
using static Foam.Flow;

namespace Checks;

[Step]
public readonly partial record struct Verify(int Item = 1)
{
    private Result<int> Execute() => Ok(Item);
}

[Step]
public sealed partial record RunCheck
{
    private IStep<int> Execute() => Verify(1);
}
```

# Related

- [FOAM104: Non-positional step input storage](./foam104.md): an extra explicit constructor on a source step is a declaration error.
- [FOAM215: Step object initializer](./foam215.md): an initializer sets inputs outside the positional constructor.
- [FOAM201: Unrecognized plan construct](./foam201.md): Foam cannot represent the expression as part of the plan.
