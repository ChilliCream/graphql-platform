---
title: "FOAM913"
metaTitle: "FOAM913: Invalid node collection - Foam"
description: "Invalid node collection: what this Foam runtime error means and how to fix it."
---

**Invalid node collection.** This is a runtime error. Foam throws it while your code runs.

# What you saw

```text wrap
[FOAM913] At 'Workflow.cs(12,5)': Cannot use collection 'cases'. The collection is uninitialized or contains a null entry. Supply an initialized collection with no null entries. See https://chillicream.com/docs/foam/diagnostics/foam913 or docs/diagnostics/foam913.md in the Foam package.
```

```text wrap
[FOAM913] Step 'Foam.Result<int>' at 'Workflow.cs(21,7)': Cannot use collection 'declaredErrors'. The collection is uninitialized or contains a null entry. Supply an initialized collection with no null entries. See https://chillicream.com/docs/foam/diagnostics/foam913 or docs/diagnostics/foam913.md in the Foam package.
```

# Why it fires

Foam rejects a default `ImmutableArray` or a collection with a null entry when it constructs or updates a plan node. It needs an initialized collection whose entries it can inspect when it checks variable reads, finds declared errors, or selects a branch. An initialized empty collection is valid.

The check covers `cases` on `Switch`, `declaredErrors` on call nodes, and `parametersRead` on call, `Ok`, `Fail`, and cancellation `Provide` nodes.

The `Call`, `CallAsync`, `Ok`, `Fail`, and `Provide` factories treat default collections as empty. `Switch` rejects default collections, as does `LeafAsync` for `declaredErrors` and the `Update` overloads that replace variable reads on a `Fail` node or a composition call.

# How to fix it

The direct plan runs on this page use an API that is still [planned](../execution-plans.md).

## The collection is uninitialized

`default` leaves the case array uninitialized, even when there are no explicit cases.

```csharp
using Foam;

var source = PlanNode.Ok<Unit, int>(1);
var plan = PlanNode.Switch(
    source,
    cases: default,
    defaultBody: source,
    static (left, right) => left == right,
    location: new("Workflow.cs", 12, 5));
```

Pass `[]` when there are no explicit cases. The switch uses its default body.

```csharp
using System;
using Foam;

var source = PlanNode.Ok<Unit, int>(1);
var plan = PlanNode.Switch(
    source,
    cases: [],
    defaultBody: source,
    static (left, right) => left == right,
    location: new("Workflow.cs", 12, 5));
Console.WriteLine((await PlanNode.RunAsync(plan, default(Unit))).Value.ToString());
```

## The collection contains a null entry

The call supplies a null entry instead of a declared error type.

```csharp
using Foam;

var plan = PlanNode.CallAsync<Unit, Result<int>, int>(static (ref _, _) => Flow.Ok(1),
    declaredErrors: [null!], location: new("Workflow.cs", 21, 7));
```

List only the types of errors the step declares. This step declares none, so pass `[]`.

```csharp
using System;
using Foam;

var plan = PlanNode.CallAsync<Unit, Result<int>, int>(static (ref _, _) => Flow.Ok(1),
    declaredErrors: [], location: new("Workflow.cs", 21, 7));
Console.WriteLine((await PlanNode.RunAsync(plan, default(Unit))).Value);
```

# Related

- [Runtime diagnostic catalog](./index.md#runtime-errors): see FOAM920 for reads of unbound plan variables.
