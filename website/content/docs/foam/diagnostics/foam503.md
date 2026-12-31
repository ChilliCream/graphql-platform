---
title: "FOAM503"
metaTitle: "FOAM503: Fallible cleanup - Foam"
description: "Fallible cleanup: what this Foam build error means and how to fix it."
---

**Fallible cleanup.** This is a build error.

# What you saw

```text wrap
Cleanup 'Buffers.Finish(Buffer)' in 'ReadDraft' is fallible. Its error set is 'Drafts.EmptyDraft'. Use an infallible Unit cleanup step for release. Do not put fallible commit work in cleanup. See https://chillicream.com/docs/foam/diagnostics/foam503 or docs/diagnostics/foam503.md in the Foam package.
```

# Why it fires

`Finally` and the explicit release callback of `Using` require a `Unit` step with no Foam failures. Cleanup runs even when the protected work fails, so a cleanup failure cannot be returned as an ordinary failure of that work. Foam reports this error if the cleanup can return a failure or if it cannot verify the cleanup's error set.

# How to fix it

The hand-written steps on this page use an API that is still [planned](../execution-plans.md).

Use these step declarations with each example below. `Buffers.Finish` combines validation and cleanup, so an empty draft prevents it from reaching `Clear`.

```csharp
using System.Text;
using Foam;
using static Foam.Flow;

namespace Drafts;

public sealed record EmptyDraft;

public static partial class Buffers
{
    [Step]
    public sealed partial record Finish(StringBuilder Buffer)
    {
        private Result<Unit> Execute()
        {
            if (Buffer.Length == 0)
            {
                return Error(new EmptyDraft());
            }

            Buffer.Clear();
            return Ok();
        }
    }
}

public static partial class Buffers
{
    [Step]
    public sealed partial record Validate(StringBuilder Buffer)
    {
        private Result<Unit> Execute() => Buffer.Length == 0 ? Error(new EmptyDraft()) : Ok();
    }
}

public static partial class Buffers
{
    [Step]
    public sealed partial record Clear(StringBuilder Buffer)
    {
        private Result<Unit> Execute()
        {
            Buffer.Clear();
            return Ok();
        }
    }
}
```

## A `Finally` cleanup can fail

`Buffers.Finish` can return `EmptyDraft`, but it is passed as cleanup rather than as part of the work.

```csharp
using System.Text;
using Foam;
using static Foam.Flow;

namespace Drafts;

[Step]
public sealed partial record ReadDraft(StringBuilder Buffer)
{
    private IStep<string> Execute() => Ok(Buffer.ToString()).Finally(Buffers.Finish(Buffer));
}
```

Move validation into `Do`. On success it keeps the draft text; on failure the caller receives `EmptyDraft`. `Finally` clears the buffer in either case.

```csharp
using System.Text;
using Foam;
using static Foam.Flow;

namespace Drafts;

[Step]
public sealed partial record ReadDraft(StringBuilder Buffer)
{
    private IStep<string> Execute() => Ok(Buffer.ToString()).Do(_ => Buffers.Validate(Buffer)).Finally(Buffers.Clear(Buffer));
}
```

## A `Using` release can fail

The third argument is for release, whether passed by position or by name. Here it tries to validate the draft after the body has already finished.

```csharp
using System.Text;
using Foam;
using static Foam.Flow;

namespace Drafts;

[Step]
public sealed partial record ReadNewDraft(string Text)
{
    private IStep<string> Execute()
        => Using(Ok(new StringBuilder(Text)), buffer => Ok(buffer.ToString()), buffer => Buffers.Finish(buffer));
}
```

Keep validation inside the body, where it can fail the operation. The release callback only clears the acquired buffer.

```csharp
using System.Text;
using Foam;
using static Foam.Flow;

namespace Drafts;

[Step]
public sealed partial record ReadNewDraft(string Text)
{
    private IStep<string> Execute()
        => Using(
            Ok(new StringBuilder(Text)),
            buffer => Ok(buffer.ToString()).Do(_ => Buffers.Validate(buffer)),
            buffer => Buffers.Clear(buffer));
}
```

## The cleanup's error set is unknown

A handwritten `IStep<Unit>` does not tell Foam which failures it can return. Foam reports the error set as `unknown` even when the implementation only returns success. This applies to `Finally` and to an explicit `Using` release.

```csharp
using System.Text;
using System.Threading.Tasks;
using Foam;
using static Foam.Flow;

namespace Drafts;

public sealed record ClearBuffer(StringBuilder Buffer) : IStep<Unit>
{
    private static readonly Plan<ClearBuffer, Unit> s_plan = new(
        PlanNode.LeafAsync<ClearBuffer, Unit>(
            static (ref step, _) => step.Execute(),
            CallContract.Empty,
            []));

    IPlan<Unit> IStep<Unit>.Plan => s_plan;

    private ValueTask<Result<Unit>> Execute()
    {
        Buffer.Clear();
        return ValueTask.FromResult<Result<Unit>>(Ok());
    }
}

[Step]
public sealed partial record ReadDraft(StringBuilder Buffer)
{
    private IStep<string> Execute() => Ok(Buffer.ToString()).Finally(new ClearBuffer(Buffer));
}
```

Use a `[Step]` leaf that does the same cleanup and returns `Ok()`. Foam can verify the empty error set of `Buffers.Clear` in the shared declarations above.

```csharp
using System.Text;
using Foam;
using static Foam.Flow;

namespace Drafts;

[Step]
public sealed partial record ReadDraft(StringBuilder Buffer)
{
    private IStep<string> Execute() => Ok(Buffer.ToString()).Finally(Buffers.Clear(Buffer));
}
```

## A wrapper uses its child as cleanup

A wrapper also does not know its child's error set. For example, `Ok().Finally(Next)` with an `IStep<Unit>` child named `Next` reports `FOAM503` on `Next` and `FOAM506` on the wrapper declaration. Foam does not count that cleanup call as running the child on the successful work path.

Run the child as the work and give `Finally` a separate, infallible cleanup step.

```csharp
using System.Text;
using Foam;

namespace Drafts;

[Step]
public sealed partial record RunAndClear(IStep<Unit> Next, StringBuilder Buffer)
{
    private IStep<Unit> Execute() => Next.Finally(Buffers.Clear(Buffer));
}
```

# What not to do

Do not use `OrElse` to turn `EmptyDraft` into `Ok()` in `Buffers.Finish` just to silence the error. The caller can receive success for an empty draft, and the recovery does not run the skipped cleanup. Keep validation or commit in the work and leave cleanup responsible only for release.

# Related

- [FOAM504: Missing resource release](./foam504.md): `Using` has neither automatic disposal nor an explicit release.
- [FOAM506: Incorrect wrapper child execution](./foam506.md): a wrapper needs to run its child once on the successful work path.
- [FOAM510: Unsupported Using callback](./foam510.md): Foam cannot compose the body or release callback.
- [Manage resources](../resources/index.md#using): commit after success and release on exit.
