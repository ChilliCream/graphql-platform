---
title: "FOAM312"
metaTitle: "FOAM312: Validate over steps without errors - Foam"
description: "Validate over steps without errors: what this Foam build warning means and how to fix it."
---

**Validate over steps without errors.** This is a build warning. Your build still succeeds.

# The message

```text wrap
'Validate' in 'Signup.ReadAccount' collects the errors of steps that have none. None of the 2 steps can fail. Run the steps with 'from' clauses, or use 'WhenAll' to run them at the same time. See https://chillicream.com/docs/foam/diagnostics/foam312 or docs/diagnostics/foam312.md in the Foam package.
```

Foam warns when no step of a `Validate` group can fail. `Validate` runs its steps one after the other and collects their failures, so over such steps it only builds a tuple. The build still succeeds. A group with at least one step that can fail is not reported, so you can load a value next to the checks. For example, both steps here always succeed:

```csharp
using Foam;
using static Foam.Flow;

namespace Signup;

public sealed record Account(string Name, string Plan);

public static partial class Accounts
{
    [Step] public sealed partial record ReadName(int Id)
    {
        private string Execute() => $"user-{Id}";
    }
}

public static partial class Accounts
{
    [Step] public sealed partial record ReadPlan(int Id)
    {
        private string Execute() => Id == 0 ? "free" : "paid";
    }
}

[Step] public sealed partial record ReadAccount(int Id)
{
    private IStep<Account> Execute()
        => Validate(Accounts.ReadName(Id), Accounts.ReadPlan(Id)).Map((name, plan) => new Account(name, plan));
}
```

Run the steps with `from` clauses:

```csharp
using Foam;

namespace Signup;

public sealed record Account(string Name, string Plan);

public static partial class Accounts
{
    [Step] public sealed partial record ReadName(int Id)
    {
        private string Execute() => $"user-{Id}";
    }
}

public static partial class Accounts
{
    [Step] public sealed partial record ReadPlan(int Id)
    {
        private string Execute() => Id == 0 ? "free" : "paid";
    }
}

[Step] public sealed partial record ReadAccount(int Id)
{
    private IStep<Account> Execute()
        => from name in Accounts.ReadName(Id)
           from plan in Accounts.ReadPlan(Id)
           select new Account(name, plan);
}
```
