---
title: "FOAM211"
metaTitle: "FOAM211: Statements before composition return - Foam"
description: "Statements before composition return: what this Foam build error means and how to fix it."
---

**Statements before composition return.** This is a build error.

# What you saw

```text wrap
'App.Job.Execute' contains statements before its composition return. Found 'var next = Id + 1;' before 'Flow.Ok(next)'. Return one composition expression. Move imperative work into a leaf. See https://chillicream.com/docs/foam/diagnostics/foam211 or docs/diagnostics/foam211.md in the Foam package.
```

# Why it fires

A composition's `Execute` must have an expression body or a block containing just one `return` with an expression. Foam builds the plan from that expression; it cannot guarantee that the plan preserves the order, effects, or branches of statements outside it.

# How to fix it

## A local holds a value used in the return

Inline a calculation if that preserves when and how often it runs.

```csharp
using Foam;

namespace App;

[Step]
public sealed partial record Job(int Id)
{
    private IStep<int> Execute()
    {
        var next = Id + 1;
        return Flow.Ok(next);
    }
}
```

```csharp
using Foam;

namespace App;

[Step]
public sealed partial record Job(int Id)
{
    private IStep<int> Execute() => Flow.Ok(Id + 1);
}
```

## A guard returns before the final return

An early `if` that returns a failure is still a statement. Put the test and both outcomes in a conditional expression so the failure still occurs only on the invalid path.

```csharp
using Foam;

[Step]
public sealed partial record CheckId(int Id)
{
    private IStep<int> Execute()
    {
        if (Id < 0)
        {
            return (Result<int>)Flow.Error(new InvalidId(Id));
        }

        return Flow.Ok(Id);
    }
}

public sealed record InvalidId(int Id);
```

```csharp
using Foam;

[Step]
public sealed partial record CheckId(int Id)
{
    private IStep<int> Execute() => Id < 0 ? Flow.Error(new InvalidId(Id)) : Flow.Ok(Id);
}

public sealed record InvalidId(int Id);
```

## The only returns are inside branches

Even when every branch returns, the body contains an `if` statement, not a single top-level `return`. Return a conditional expression instead, or use a switch expression for multiple cases. With no final top-level return expression, the message quotes the statement without a `before` phrase.

```csharp
using Foam;

[Step]
public sealed partial record ChooseLabel(bool IsReady)
{
    private IStep<string> Execute()
    {
        if (IsReady)
        {
            return Flow.Ok("Ready");
        }
        else
        {
            return Flow.Ok("Waiting");
        }
    }
}
```

```csharp
using Foam;

[Step]
public sealed partial record ChooseLabel(bool IsReady)
{
    private IStep<string> Execute()
    {
        return IsReady ? Flow.Ok("Ready") : Flow.Ok("Waiting");
    }
}
```

## A loop or other imperative work runs before the return

Move the work into a leaf that returns `Result<T>` and call that leaf as part of the plan. Keep the calculation in the leaf so it runs when that step executes.

```csharp
using Foam;

[Step]
public sealed partial record CountItems(string[] Items)
{
    private IStep<int> Execute()
    {
        var count = 0;
        foreach (var item in Items)
        {
            if (item.Length > 0)
            {
                count++;
            }
        }

        return Flow.Ok(count);
    }
}
```

```csharp
using Foam;
using static Steps;

[Step]
public sealed partial record CountItems(string[] Items)
{
    private IStep<int> Execute() => CountNonEmpty(Items);
}

[Step]
public sealed partial record CountNonEmpty(string[] Items)
{
    private Result<int> Execute()
    {
        var count = 0;
        foreach (var item in Items)
        {
            if (item.Length > 0)
            {
                count++;
            }
        }

        return Flow.Ok(count);
    }
}
```

# Related

- [FOAM201: Unrecognized plan construct](./foam201.md): the return expression itself has no supported plan form.
- [FOAM205: Step used as data](./foam205.md): the composition creates a step without composing it.
- [FOAM212: Helper returning a step](./foam212.md): a helper hides the composition's step calls.
- [FOAM213: Dynamically built step](./foam213.md): runtime data determines the shape of the work.
- [FOAM217: Directive inside composition](./foam217.md): a directive appears inside `Execute`.
- [Composition](../composition/index.md): supported branches and when to use a leaf.
