---
title: "FOAM511"
metaTitle: "FOAM511: Unsupported cancellation handler - Foam"
description: "Unsupported cancellation handler: what this Foam build error means and how to fix it."
---

**Unsupported cancellation handler.** This is a build error.

# What you saw

```text wrap
'App.Job' cannot compose the cancellation handler 'Cancel'. The handler does not expose a direct Foam failure. Use a parameterless failure lambda of the form '() => Error(error)', with your cancellation error. See https://chillicream.com/docs/foam/diagnostics/foam511 or docs/diagnostics/foam511.md in the Foam package.
```

# Why it fires

In a composition, the cancellation-token overload of `Provide` needs an inline, parameterless expression lambda whose body is a direct call to Foam's `Error`. Otherwise the generator cannot identify the cancellation failure to include in the plan and its error contract.

# How to fix it

Use `() => Error(error)` for `onCancellation`. If your lambda takes a parameter, remove it: a one-parameter lambda also causes C# error `CS1593` because `onCancellation` is a `Func<Failure>`.

## The handler is a method group or stored delegate

C# accepts `Cancel` as a `Func<Failure>`, but Foam needs to see the failure at the `Provide` call. The same rule applies if `Cancel` is a field holding a delegate.

```csharp
using System.Threading;
using Foam;
using static Foam.Flow;

namespace App;

public sealed record JobCanceled;

[Step]
public sealed partial record Job(CancellationToken Token)
{
    private static Failure Cancel() => Error(new JobCanceled());

    private IStep<int> Execute() => Provide(Ok(1), Token, Cancel);
}
```

Pass the lambda directly instead of passing the method or delegate by name.

```csharp
using System.Threading;
using Foam;
using static Foam.Flow;

namespace App;

public sealed record JobCanceled;

[Step]
public sealed partial record Job(CancellationToken Token)
{
    private IStep<int> Execute() => Provide(Ok(1), Token, () => Error(new JobCanceled()));
}
```

## The handler has a block body

A `return` inside braces is not an expression body. An anonymous `delegate { ... }` is not a lambda and is rejected too.

```csharp
using System.Threading;
using Foam;
using static Foam.Flow;

namespace App;

public sealed record JobCanceled;

[Step]
public sealed partial record Job(CancellationToken Token)
{
    private IStep<int> Execute() => Provide(Ok(1), Token, () => { return Error(new JobCanceled()); });
}
```

Use `() =>` followed by the `Error` call, without braces or `return`.

```csharp
using System.Threading;
using Foam;
using static Foam.Flow;

namespace App;

public sealed record JobCanceled;

[Step]
public sealed partial record Job(CancellationToken Token)
{
    private IStep<int> Execute() => Provide(Ok(1), Token, () => Error(new JobCanceled()));
}
```

## The lambda calls a helper that returns `Failure`

An expression lambda does not help if its body still hides the call to `Error`.

```csharp
using System.Threading;
using Foam;
using static Foam.Flow;

namespace App;

public sealed record JobCanceled;

[Step]
public sealed partial record Job(CancellationToken Token)
{
    private static Failure MakeFailure() => Error(new JobCanceled());

    private IStep<int> Execute() => Provide(Ok(1), Token, () => MakeFailure());
}
```

If you need the helper, return the error value from it and call `Error` in the lambda.

```csharp
using System.Threading;
using Foam;
using static Foam.Flow;

namespace App;

public sealed record JobCanceled;

[Step]
public sealed partial record Job(CancellationToken Token)
{
    private static JobCanceled MakeError() => new();

    private IStep<int> Execute() => Provide(Ok(1), Token, () => Error(MakeError()));
}
```

## The lambda chooses between failures

Even if both branches call `Error`, the handler body is a conditional, not a direct call.

```csharp
using System.Threading;
using Foam;
using static Foam.Flow;

namespace App;

public sealed record JobCanceled(string Reason);

[Step]
public sealed partial record Job(CancellationToken Token, bool TimedOut)
{
    private IStep<int> Execute()
        => Provide(
            Ok(1),
            Token,
            () => TimedOut ? Error(new JobCanceled("Timed out")) : Error(new JobCanceled("Canceled")));
}
```

When only the error data varies, make the choice inside the argument to `Error`.

```csharp
using System.Threading;
using Foam;
using static Foam.Flow;

namespace App;

public sealed record JobCanceled(string Reason);

[Step]
public sealed partial record Job(CancellationToken Token, bool TimedOut)
{
    private IStep<int> Execute()
        => Provide(Ok(1), Token, () => Error(new JobCanceled(TimedOut ? "Timed out" : "Canceled")));
}
```

## The call binds to a different method

A method that wraps `Error` is not enough. Here, the lambda calls `Job.Canceled`, not `Foam.Flow.Error`.

```csharp
using System.Threading;
using Foam;
using static Foam.Flow;

namespace App;

public sealed record JobCanceled;

[Step]
public sealed partial record Job(CancellationToken Token)
{
    private static Failure Canceled(JobCanceled error) => Flow.Error(error);

    private IStep<int> Execute() => Provide(Ok(1), Token, () => Canceled(new JobCanceled()));
}
```

Call `Flow.Error` explicitly.

```csharp
using System.Threading;
using Foam;
using static Foam.Flow;

namespace App;

public sealed record JobCanceled;

[Step]
public sealed partial record Job(CancellationToken Token)
{
    private IStep<int> Execute() => Provide(Ok(1), Token, () => Flow.Error(new JobCanceled()));
}
```

# Related

- [FOAM509: Unknown provided resource type](./foam509.md) and [FOAM510: Unsupported Using callback](./foam510.md): errors in the provided resource or in a `Using` callback.
- [Resources: custom cancellation scopes](../errors/timeout.md).
