---
title: "FOAM927"
metaTitle: "FOAM927: Recursion too deep - Foam"
description: "Recursion too deep: what this Foam runtime error means and how to fix it."
---

**Recursion too deep.** This is a runtime error. Foam throws it while your code runs.

# What you saw

```text wrap
[FOAM927] Step 'CountLinks' at 'Program.cs(25,60)': A recursive call is too deep. The stack has no room for another call. Check the data for a cycle, or use a step that loops. See https://chillicream.com/docs/foam/diagnostics/foam927 or docs/diagnostics/foam927.md in the Foam package.
```

The message also identifies the recursive call's source location when available.

# Why it fires

Foam checks for stack space before entering a recursive composition call. If the check fails, `ExecuteAsync` throws `InvalidOperationException` when awaited. There is no fixed depth limit: available stack and the work at each level determine how far a run can go.

The check is best effort. A single level that uses a large amount of stack can still overflow it and end the process before the next check. If the recursion suspends at every level, it does not accumulate stack frames across those suspensions; the depth then depends on available memory.

# How to fix it

## The input links back to itself

`CountLinks` stops when there is no next link. This input never reaches the end. Save the example as `Program.cs`: it runs until the stack check fails, then prints the FOAM927 message above.

```csharp
using System;
using Foam;
using static Foam.Flow;
using static Steps;

var link = new Link();
link.Next = link;
try
{
    await new StepExecutor().ExecuteAsync(CountLinks(link));
}
catch (InvalidOperationException error) when (Equals(error.Data["foam.code"], "FOAM927"))
{
    Console.WriteLine(error.Message);
}

public sealed class Link
{
    public Link? Next { get; set; }
}

[Step]
public sealed partial record CountLinks(Link? Link)
{
    private IStep<int> Execute() => Link is null ? Ok(0) : CountLinks(Link.Next).Map(count => count + 1);
}
```

Remove the cycle from the data so it can reach the base case. This program prints `2`:

```csharp
using System;
using Foam;
using static Foam.Flow;
using static Steps;

var link = new Link { Next = new Link() };
var result = await new StepExecutor().ExecuteAsync(CountLinks(link));
Console.WriteLine(result.Value);

public sealed class Link
{
    public Link? Next { get; set; }
}

[Step]
public sealed partial record CountLinks(Link? Link)
{
    private IStep<int> Execute() => Link is null ? Ok(0) : CountLinks(Link.Next).Map(count => count + 1);
}
```

If callers can supply cyclic inputs, check for repeated nodes and reject the cycle before descending. If valid input can be very deep, move the traversal into a leaf step that uses a loop instead of recursive calls.

# Related

- [Compose recursive steps](../composition/for-each.md#recursion): use a base case and call `ExecuteAsync`.
- [FOAM203: Endless recursion](./foam203.md): the generator can detect some steps that never return, but it cannot inspect the runtime input.
