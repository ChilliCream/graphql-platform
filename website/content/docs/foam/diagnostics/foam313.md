---
title: "FOAM313"
metaTitle: "FOAM313: Retry on an error that the step cannot have - Foam"
description: "Retry on an error that the step cannot have: what this Foam build warning means and how to fix it."
---

**Retry on an error that the step cannot have.** This is a build warning. Your build still succeeds.

# The message

```text wrap
'Retry' in 'Signup.Reserve' never retries 'Signup.StoreBusy'. 'Validate(Bookings.Write.ReserveName(Name), Bookings.Write.ReserveSeat(Seats))' can fail only with 'Foam.ValidationFailed'. Retry an error from that list, or move the 'Retry' to the step that fails with 'Signup.StoreBusy'. See https://chillicream.com/docs/foam/diagnostics/foam313 or docs/diagnostics/foam313.md in the Foam package.
```

Foam warns when `Retry` from the [Foam.Resilience](../errors/retry.md) package names an error that its source cannot fail with. Such a retry never runs the source again. The build still succeeds. Here, [`Validate`](../errors/handling-errors.md#validate) collects the failures of its steps into one `ValidationFailed`, so no `StoreBusy` reaches the `Retry`:

```csharp
using Foam;
using Foam.Resilience;
using static Foam.Flow;
using static Foam.Resilience.Schedule;

namespace Signup;

public sealed record StoreBusy;

public static partial class Bookings
{
    public static partial class Write
    {
        [Step] public sealed partial record ReserveName(string Name)
        {
            private Result<string> Execute() => Name.Length == 0 ? Error(new StoreBusy()) : Ok(Name);
        }
    }
}

public static partial class Bookings
{
    public static partial class Write
    {
        [Step] public sealed partial record ReserveSeat(int Seats)
        {
            private Result<int> Execute() => Seats == 0 ? Error(new StoreBusy()) : Ok(Seats);
        }
    }
}

[Step] public sealed partial record Reserve(string Name, int Seats)
{
    private IStep<(string, int)> Execute()
        => Validate(Bookings.Write.ReserveName(Name), Bookings.Write.ReserveSeat(Seats)).Retry(On<StoreBusy>(Recurs(3)));
}
```

Retry the step that fails with the error:

```csharp
using Foam;
using Foam.Resilience;
using static Foam.Flow;
using static Foam.Resilience.Schedule;

namespace Signup;

public sealed record StoreBusy;

public static partial class Bookings
{
    public static partial class Write
    {
        [Step] public sealed partial record ReserveName(string Name)
        {
            private Result<string> Execute() => Name.Length == 0 ? Error(new StoreBusy()) : Ok(Name);
        }
    }
}

public static partial class Bookings
{
    public static partial class Write
    {
        [Step] public sealed partial record ReserveSeat(int Seats)
        {
            private Result<int> Execute() => Seats == 0 ? Error(new StoreBusy()) : Ok(Seats);
        }
    }
}

[Step] public sealed partial record Reserve(string Name, int Seats)
{
    private IStep<(string, int)> Execute()
        => Validate(
            Bookings.Write.ReserveName(Name).Retry(On<StoreBusy>(Recurs(3))),
            Bookings.Write.ReserveSeat(Seats).Retry(On<StoreBusy>(Recurs(3))));
}
```

Foam reports the warning only when it knows every error of the source. It is silent for a source with open errors, such as a handwritten step or the child of a wrapper, and for a source with a step whose outcome Foam rejects ([FOAM301](./foam301.md) or [FOAM302](./foam302.md)).

# A base class or an interface does not match

`Retry` compares the type of a failure exactly. `On<ITransient>` does not match a failure with a `StoreBusy` that implements `ITransient`, and `On<object>` matches no failure. Foam names the errors of the source that derive from the type:

```text wrap
'Retry' in 'Signup.Reserve' never retries 'Signup.ITransient'. 'Bookings.Write.ReserveName(Name)' can fail only with 'Signup.StoreBusy'. 'Retry' matches the error type exactly, so 'Signup.ITransient' does not match 'Signup.StoreBusy'. Retry 'Signup.StoreBusy' instead. See https://chillicream.com/docs/foam/diagnostics/foam313 or docs/diagnostics/foam313.md in the Foam package.
```

Name the type that the failure has. For `Error(value)`, that is the declared type of `value`. A value that `MapError` returns keeps its run-time type, which can be below the type that the contract lists. Foam then stays silent for a `Retry` that names such a type.
