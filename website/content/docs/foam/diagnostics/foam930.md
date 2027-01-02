---
title: "FOAM930"
metaTitle: "FOAM930: Missing step entry - Foam"
description: "Missing step entry: what this Foam runtime error means and how to fix it."
---

**Missing step entry.** This is a runtime error. Foam throws it while your code runs.

# What you saw

```text wrap
[FOAM930] Cannot run step 'ReadAnswer'. Its plan is marked 'IsRunByStepEntry', but the step does not implement 'RunAsync'. Implement 'RunAsync' on the step, or remove 'IsRunByStepEntry' from its plan. See https://chillicream.com/docs/foam/diagnostics/foam930 or docs/diagnostics/foam930.md in the Foam package.
```

# Why it fires

A plan with `IsRunByStepEntry` tells the runtime to call the step's own `RunAsync` instead of walking the plan. A step that does not implement `RunAsync` gets the default, which runs the plan. The two would call each other without end, so Foam throws `InvalidOperationException` instead. Generated steps implement the entry and set the mark themselves. Only a handwritten step can reach this error.

# How to fix it

The hand-written plans on this page use an API that is still [planned](../execution-plans.md).

Save the example as `Program.cs`. `ReadAnswer` marks its plan but has no `RunAsync`:

```csharp
using System;
using Foam;

await new StepExecutor().ExecuteAsync(new ReadAnswer());

public sealed class ReadAnswer : IStep<int>
{
    private static readonly Plan<ReadAnswer, int> s_plan = new(
        PlanNode.LeafAsync<ReadAnswer, int>(
            static (ref ReadAnswer _, StepContext _) => new(Flow.Ok(42)),
            CallContract.Empty,
            []))
    {
        IsRunByStepEntry = true
    };

    IPlan<int> IStep<int>.Plan => s_plan;
}
```

Remove the mark. The step then needs only its plan:

```csharp
using System;
using Foam;

var result = await new StepExecutor().ExecuteAsync(new ReadAnswer());
Console.WriteLine(result.Value);

public sealed class ReadAnswer : IStep<int>
{
    private static readonly Plan<ReadAnswer, int> s_plan = new(
        PlanNode.LeafAsync<ReadAnswer, int>(
            static (ref ReadAnswer _, StepContext _) => new(Flow.Ok(42)),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;
}
```

# Related

- [FOAM910: Missing callee plan](./foam910.md): another error from a handwritten plan.
