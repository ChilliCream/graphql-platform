---
title: "FOAM902"
metaTitle: "FOAM902: Value read on failure - Foam"
description: "Value read on failure: what this Foam runtime error means and how to fix it."
---

**Value read on failure.** This is a runtime error. Foam throws it while your code runs.

# What you saw

```text wrap
[FOAM902] Cannot read 'Result<T>.Value'. The result is a failure. Check 'IsOk' before reading 'Value'. Use 'Error' on the failure path. See https://chillicream.com/docs/foam/diagnostics/foam902 or docs/diagnostics/foam902.md in the Foam package.
```

# Why it fires

A failed `Result<T>` carries a declared failure, not a success value. Returning the failure is valid, but reading `Value` on that result throws `InvalidOperationException`.

# How to fix it

## The caller reads `Value` after a step fails

The lookup returns a failure. The caller reads `Value` without checking the result.

```csharp
using System;
using Foam;
using static Foam.Flow;
using static Steps;

IStep<string> lookup = GetProjectName(2);
var result = await new StepExecutor().ExecuteAsync(lookup);
Console.WriteLine(result.Value);

internal sealed record ProjectNotFound;

[Step]
internal sealed partial record GetProjectName(int Id)
{
    private Result<string> Execute() => Id == 1 ? Ok("Draft") : Error(new ProjectNotFound());
}
```

Check `IsOk` first. Read `Value` on success and handle `Error` on the other path. The lookup still fails, but the caller prints `Project not found.` and completes without throwing.

```csharp
using System;
using Foam;
using static Foam.Flow;
using static Steps;

IStep<string> lookup = GetProjectName(2);
var result = await new StepExecutor().ExecuteAsync(lookup);
if (result.IsOk)
{
    Console.WriteLine(result.Value);
}
else if (result.Error.Value is ProjectNotFound)
{
    Console.WriteLine("Project not found.");
}

internal sealed record ProjectNotFound;

[Step]
internal sealed partial record GetProjectName(int Id)
{
    private Result<string> Execute() => Id == 1 ? Ok("Draft") : Error(new ProjectNotFound());
}
```

# Related

- [FOAM901: Uninitialized outcome](./foam901.md): reading `Value` on a default result reports FOAM901 instead.
- [FOAM903: Failure read on success](./foam903.md): reading `Error` on a successful result reports FOAM903.
- [Run a step on its own](../running-steps.md#run-a-step-in-a-script-or-a-test): inspect both outcomes after `ExecuteAsync`.
