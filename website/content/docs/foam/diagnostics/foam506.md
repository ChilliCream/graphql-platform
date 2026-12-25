---
title: "FOAM506"
metaTitle: "FOAM506: Incorrect wrapper child execution - Foam"
description: "Incorrect wrapper child execution: what this Foam build error means and how to fix it."
---

**Incorrect wrapper child execution.** This is a build error.

# What you saw

```text wrap
Wrapper 'ReadCount' does not run child 'Next' exactly once on every successful path. A successful path runs it '0' times. Run the original child 'Next' once on each successful path. Do not replace the child with a synthetic Ok. See https://chillicream.com/docs/foam/diagnostics/foam506 or docs/diagnostics/foam506.md in the Foam package.
```

# Why it fires

A checked wrapper must run its `IStep<T>` child exactly once on every path that returns success. If a successful path skips or repeats the child, Foam cannot guarantee that the caller's work runs exactly once.

# How to fix it

## The wrapper never runs the child

`Ok(0)` returns success without reading the count from `Next`.

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record ReadCount(IStep<int> Next)
{
    private IStep<int> Execute() => Ok(0);
}
```

Return `Next` from `Execute()` so the plan runs the original child and returns its outcome.

```csharp
using Foam;

[Step]
public sealed partial record ReadCount(IStep<int> Next)
{
    private IStep<int> Execute() => Next;
}
```

## A successful branch skips the child

When `AddOffset` is false, `Ok(0)` bypasses `Next`.

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record ReadWithOffset(IStep<int> Next, bool AddOffset)
{
    private IStep<int> Execute() => AddOffset ? Next.Map(value => value + 1) : Ok(0);
}
```

Run `Next` in both branches. Keep the offset only in the branch that needs it.

```csharp
using Foam;

[Step]
public sealed partial record ReadWithOffset(IStep<int> Next, bool AddOffset)
{
    private IStep<int> Execute() => AddOffset ? Next.Map(value => value + 1) : Next;
}
```

## A successful path runs the child twice

`Then` runs `Next` again after its first success.

```csharp
using Foam;

[Step]
public sealed partial record ReadTwice(IStep<int> Next)
{
    private IStep<int> Execute() => Next.Then(_ => Next);
}
```

Remove the second visit so the plan uses the result of the first.

```csharp
using Foam;

[Step]
public sealed partial record ReadTwice(IStep<int> Next)
{
    private IStep<int> Execute() => Next;
}
```

# What not to do

Do not replace the child with a synthetic `Ok(...)`. That makes the wrapper succeed without running the caller's work.

# Related

- [FOAM505: Invalid wrapper signature](./foam505.md): the declaration does not expose a supported child.
- [FOAM507: Recovery inside open wrapper contract](./foam507.md): handle the child's errors at the wrapper call site, where they are known.
- [FOAM508: Omitted wrapper child](./foam508.md): the call does not supply the child explicitly.
- [What Foam checks in wrappers](../wrapping-steps.md).
