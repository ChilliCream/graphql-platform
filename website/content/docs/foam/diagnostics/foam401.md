---
title: "FOAM401"
metaTitle: "FOAM401: Missing input condition - Foam"
description: "FOAM401 means that Foam cannot verify a required condition on every path to a step. Read the message, find the cause and fix it."
---

The build error FOAM401 means that Foam cannot verify a required [condition](../conditions/index.md) on every path to a step call.

In these examples, `Projects.Write.Rename` requires `Writable` on the project it saves. `Projects.CanWrite` guarantees that condition on success (`Ensures`). Foam verifies that `Projects.CanWrite` tests the answer from `IsWritable` and trusts a `true` answer (`Proves`).

The error message begins like this:

```text wrap
error FOAM401: 'Projects.Write.Rename(project, Name)' requires 'Writable' on input 'Project' with value 'project'.
```

`Project` is the name of the input of `Projects.Write.Rename`, while `project` is the value that the operation passes to that input.

Follow `project` back from the call to `Projects.Write.Rename`. `Projects.CanWrite` has to succeed for that same value on every path to the call. The sections below show what can be wrong.

# The check is missing

If your operation passes the project straight from `Projects.GetById` to `Projects.Write.Rename`, run `Projects.CanWrite` between the two, as in this example:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
where Projects.CanWrite(project)
from renamed in Projects.Write.Rename(project, Name)
select renamed
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => Projects.CanWrite(project))
    .Then(project => Projects.Write.Rename(project, Name))
```

</Fluent>
</SyntaxTabs>

Both `where` and `Do` run a check and continue with the same project if it succeeds.

If the project is read-only, `Projects.CanWrite` returns an `AccessDenied` error to the caller, and `Projects.Write.Rename` does not run.

## The write is inside a transaction

For `Transaction(Projects.Write.Rename(project, Name))`, applying the suggested fix at the call to `Rename` puts the check inside the [transaction wrapper](../resources/transactions.md). That builds, but even a denied request opens and releases a transaction.

Usually, the check can run before the wrapper, as `Projects.CanWrite` only reads the project you already loaded:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
where Projects.CanWrite(project)
from renamed in Transaction(Projects.Write.Rename(project, Name))
select renamed
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => Projects.CanWrite(project))
    .Then(project => Transaction(Projects.Write.Rename(project, Name)))
```

</Fluent>
</SyntaxTabs>

If the check must see the same database state as the write, put both the read and the check inside the transaction with the write.

# The composition does not call the step

Foam checks the conditions of a step only where the composition calls it. A stored `Projects.Write.Rename` from another project does not show the call. Even if the composition runs `Projects.CanWrite`, it cannot show that the check applies to that `Projects.Write.Rename`.

```csharp
using Foam;
using ProjectTracker;

namespace App;

[Step]
public sealed partial record RenameStored(Project Project, string Name)
{
    private readonly Projects.Write.Rename _pending = Projects.Write.Rename(Project, Name);

    private IStep<Project> Execute() => _pending; // FOAM401
}
```

Call `Projects.Write.Rename` in the composition itself and check the project you pass to it. If the condition is not visible from your project, Foam reports [FOAM205](./foam205.md) instead. Put the checked composition in the project that can see the condition, and call that composition.

```csharp
using Foam;
using ProjectTracker;
using static Foam.Flow;

namespace App;

[Step]
public sealed partial record RenameStored(Project Project, string Name)
{
    private IStep<Project> Execute()
        => Ok(Project)
            .Do(project => Projects.CanWrite(project))
            .Then(project => Projects.Write.Rename(project, Name));
}
```

# The check ran on a different project

A check establishes a condition only for the exact value it receives. In this example, `Projects.CanWrite` checks the loaded `project`. The operation then creates a copy with the ID `7` and passes `copy` to `Projects.Write.Rename`:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
where Projects.CanWrite(project)
let copy = project with { Id = 7 }
from renamed in Projects.Write.Rename(copy, Name) // FOAM401
select renamed
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => Projects.CanWrite(project))
    .Map(project => project with { Id = 7 })
    .Then(copy => Projects.Write.Rename(copy, Name)) // FOAM401
```

</Fluent>
</SyntaxTabs>

A copy could also have a different value for the project's `Writable` property, which `IsWritable` reads. Foam does not look at which property was changed, so the successful check on the original does not count for the copy.

## Check a changed copy

Make the copy first, then check it under its own name. This operation builds:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
let copy = project with { Id = 7 }
where Projects.CanWrite(copy)
from renamed in Projects.Write.Rename(copy, Name)
select renamed
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Map(project => project with { Id = 7 })
    .Do(copy => Projects.CanWrite(copy))
    .Then(copy => Projects.Write.Rename(copy, Name))
```

</Fluent>
</SyntaxTabs>

`IsWritable` reads the flag copied from the original project. It does not look in the store, so the check tells you nothing about whether a stored project with the ID `7` may be changed. If you want to rename that project, load it with `Projects.GetById` and check it instead.

## Compute the value once

Foam evaluates the expression of a `let` or a `Map` once and gives the result to every step that uses the name. A check on that name therefore counts for all of them. Writing the expression again gives you a new value, even if it reads the same property. After `let owner = project.Owner` and a check on `owner`, pass `owner` to the next step, not `project.Owner`.

# The value is converted for each call

C# can convert a value when you pass it to a step. In this example, a `ProjectDraft` turns into a `Project` wherever a step expects one:

```csharp
public sealed record ProjectDraft(int Id, string Name)
{
    public static implicit operator Project(ProjectDraft draft)
        => new(draft.Id, draft.Name, Writable: true);
}
```

`Projects.CanWrite` and `Projects.Write.Rename` both receive a project made from `draft`, but C# creates a separate one for each call. The project that `Projects.Write.Rename` receives has not been checked:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
let draft = new ProjectDraft(project.Id, "Draft")
where Projects.CanWrite(draft)
from renamed in Projects.Write.Rename(draft, Name) // FOAM401
select renamed
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Map(project => new ProjectDraft(project.Id, "Draft"))
    .Do(draft => Projects.CanWrite(draft))
    .Then(draft => Projects.Write.Rename(draft, Name)) // FOAM401
```

</Fluent>
</SyntaxTabs>

Convert the value once, before the check. Both steps then receive the same project:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
let draft = (Project)new ProjectDraft(project.Id, "Draft")
where Projects.CanWrite(draft)
from renamed in Projects.Write.Rename(draft, Name)
select renamed
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Map(project => (Project)new ProjectDraft(project.Id, "Draft"))
    .Do(draft => Projects.CanWrite(draft))
    .Then(draft => Projects.Write.Rename(draft, Name))
```

</Fluent>
</SyntaxTabs>

## Foam cannot be sure of the type

You can get the same error without a conversion in your code. A method can have several overloads with different return types, and C# picks one by the types of the arguments. While Foam reads your operation, the code for your steps does not exist yet, so C# may pick another overload than in the finished build. This can happen when an argument is a step itself, or a value whose type Foam does not know.

Foam does not accept a check on such a value. State the type with a cast, as in `let copy = (Project)CreateCopy(...)`, and check `copy`.

In a call to a generic wrapper such as `Guarded<T>([Requires<Writable>] T Value, IStep<T> Child)`, the child decides the type of `Value`, so an uncertain type in the child also makes Foam reject the checked `project`. Write the type argument, as in `Guarded<Project>(project, Ok(CreateCopy(...)))`, or cast in the child, as in `Guarded(project, Ok((Project)CreateCopy(...)))`.

# The denial is turned into a success

`OrElse` lets you handle an expected error from a step. In this example, it turns the `AccessDenied` error from `Projects.CanWrite` into a success by returning `Ok()`:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
where Projects.CanWrite(project)
    .OrElse(error => error switch { AccessDenied => Ok(), _ => error })
from renamed in Projects.Write.Rename(project, Name) // FOAM401
select renamed
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => Projects.CanWrite(project)
        .OrElse(error => error switch { AccessDenied => Ok(), _ => error }))
    .Then(project => Projects.Write.Rename(project, Name)) // FOAM401
```

</Fluent>
</SyntaxTabs>

A read-only project could now reach `Projects.Write.Rename`, so Foam rejects the operation. Remove the `OrElse` call so that the caller receives `AccessDenied` and `Projects.Write.Rename` does not run.

# The check does not always run

The function `When` runs a step only if its condition is true. In this example, it runs `Projects.CanWrite` only if `IsExternal`, a `bool` input of the operation, is true:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
where When(IsExternal, Projects.CanWrite(project))
from renamed in Projects.Write.Rename(project, Name) // FOAM401
select renamed
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => When(IsExternal, Projects.CanWrite(project)))
    .Then(project => Projects.Write.Rename(project, Name)) // FOAM401
```

</Fluent>
</SyntaxTabs>

If `IsExternal` is false, `Projects.CanWrite` does not run and `Projects.Write.Rename` would receive an unchecked project. To fix the error, remove `When` so that the check always runs.

# The answer of the check is not tested

A check can return a `bool` instead of failing. `Projects.HasWriteAccess` marks its input with `When = true`, so the project is `Writable` only when the answer is `true`:

```csharp
public static partial class Projects
{
    [Step]
    public readonly partial record struct HasWriteAccess([Proves<Writable>(When = true)] Project Project)
    {
        private bool Execute() => Project.Writable;
    }
}
```

This operation runs the check but ignores its answer:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
from allowed in Projects.HasWriteAccess(project)
from renamed in Projects.Write.Rename(project, Name) // FOAM401
select renamed
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Then(project => Projects.HasWriteAccess(project)
        .Then(allowed => Projects.Write.Rename(project, Name))) // FOAM401
```

</Fluent>
</SyntaxTabs>

The message then names the check and the answer it needs: `'Projects.HasWriteAccess(project)' proves 'Writable' only when its answer is 'true'. Test the answer in a conditional, alone or as an operand of '&&'.`

Test the answer and return an error when it is `false`:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
from allowed in Projects.HasWriteAccess(project)
where allowed ? Ok() : Error(new AccessDenied(project.Id))
from renamed in Projects.Write.Rename(project, Name)
select renamed
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => Projects.HasWriteAccess(project)
        .Then(allowed => allowed ? Ok() : Error(new AccessDenied(project.Id))))
    .Then(project => Projects.Write.Rename(project, Name))
```

</Fluent>
</SyntaxTabs>

Foam follows `allowed`, `!allowed` and conditions that combine them with `&&`, `||` and `!`. In the true branch of `allowed && IsExternal`, `allowed` is `true`. In the false branch of `allowed || IsExternal`, `allowed` is `false`. The other branch proves nothing, because either operand can decide it.

A comparison such as `allowed == true`, a pattern such as `allowed is true`, a `switch` and the operators `&` and `|` do not count. If the type of an operand is not known to be `bool`, test the answer in a conditional of its own.

The same rules apply to a [method with `Proves` on an input](../conditions/index.md#check-with-a-method). Test the call itself, as in `project.IsWritable() ? ... : ...`, or name its answer with `let`. The call proves nothing if the method that C# calls does not have the attribute, if you pass another value than the one `Projects.Write.Rename` receives, or if C# could still pick another overload. In the last case, [state the type](#foam-cannot-be-sure-of-the-type) of the argument.

The answer also has to be the one that the check gave. A `bool` that `Map` computes, that `OrElse` returns in place of an error, or that another operation returns does not count. A wrapper that returns the value of its child, such as a transaction around the check, keeps the answer, so you can test its `bool`.

# The check receives a boxed struct

If the input of the check has the type `object` or an interface and you pass a struct, C# copies the struct into a new object. The check then establishes the condition for that object, not for your struct. Declare the input of the check with the type of the struct, or use a class. If no visible check takes the struct itself, Foam reports [FOAM403](./foam403.md) instead.

If you want one check to accept several types, use a type parameter instead of `object` for its input. That way, you can pass a struct to the check without boxing it.

Here `ProjectKey` is a struct. Before you can pass a key to `Projects.Write.Remove`, you need to establish `Deletable` for that key:

```csharp
public readonly record struct ProjectKey(int Id);

public interface IPermissionProof
{
    static abstract string Permission { get; }
}

public sealed class Deletable : IPermissionProof
{
    public static string Permission => "project:delete";
}

public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public readonly partial record struct Remove(
            [Requires<Deletable>] ProjectKey Key)
        {
            private void Execute(ProjectStore store) => store.Remove(Key.Id);
        }
    }
}
```

`Projects.RequirePermission` takes the value as `T`. Its second type parameter, `TProof`, lets the caller [choose the condition to prove](../conditions/index.md#use-one-check-for-many-conditions).

```csharp
public interface ICurrentUser
{
    bool Has<T>(string permission, T resource);
}

public sealed record PermissionDenied(string Permission);

public static partial class Projects
{
    [Step]
    public readonly partial record struct RequirePermission<T, TProof>(
        [Proves(nameof(TProof))] T Resource)
        where TProof : IPermissionProof
    {
        private Result<Unit> Execute(ICurrentUser user)
            => user.Has(TProof.Permission, Resource)
                ? Ok()
                : Error(new PermissionDenied(TProof.Permission));
    }
}
```

Write both types at the call: `ProjectKey` for the input and `Deletable` for the condition. `Projects.RequirePermission<object, Deletable>(key)` would box the key again. With `ProjectKey`, the check proves `Deletable` for the same key that `Projects.Write.Remove` receives, and the operation builds:

<SyntaxTabs>
<Linq>

```csharp
from key in Ok(new ProjectKey(Id))
where Projects.RequirePermission<ProjectKey, Deletable>(key)
from removed in Projects.Write.Remove(key)
select removed
```

</Linq>
<Fluent>

```csharp
Ok(new ProjectKey(Id))
    .Do(key => Projects.RequirePermission<ProjectKey, Deletable>(key))
    .Then(key => Projects.Write.Remove(key))
```

</Fluent>
</SyntaxTabs>

# The operation can change the checked value

Foam does not track conditions for a name that the operation writes to, wherever the write is. The writes are the ones that [FOAM201](./foam201.md#a-copied-expression-writes-or-hides-a-composition-value) lists. Checking the name again does not help. Give the changed value a new name and check that name, as in [Check a changed copy](#check-a-changed-copy).

If the checked value is a struct, a call to one of its methods counts as a write unless the method is `readonly`, even when it changes nothing. A call to an extension method that takes the struct by `ref` counts as well. Mark the method, or the whole struct, `readonly`.

For a struct returned by a step, Foam works from a list of the methods that its type can reach. The list ends after five nested members, or earlier when a `ref` property or indexer leads back to the same type. Behind that end, these uses remove the condition too:

- a call to any method except `Equals`, `GetHashCode`, `ToString` and `CompareTo`, even when it is `readonly`
- a comparison with `null`
- passing the value to a method that Foam cannot resolve yet

A condition is also lost when an extension with a `ref` receiver is in scope and has the name of a member that your code uses, even if that extension takes another type:

- an indexer extension, for an index such as `value[0]`
- an extension property `Length` or `Count`, for an index from the end or a range such as `value[^1]` or `value[1..]`
- an extension method `Cast`, for a range variable with a type such as `from int id in value`

Foam does not notice when a property getter or an indexer getter changes the struct. The same is true of `Equals`, `GetHashCode`, `ToString` and `CompareTo`, of the `GetEnumerator` that `foreach` or a spread calls, and of the `GetAsyncEnumerator` that `await foreach` calls. The condition then still counts, although it may no longer hold. Mark these members `readonly`, and the C# compiler reports such a change.

# An optional input is left out

Suppose `Items.Write.Reserve` declares the input `[Requires<Positive>] int Quantity = 1`. Calling `Items.Write.Reserve()` uses the default value `1`, but no step has established `Positive` for it, so Foam reports FOAM401 for the whole call. Passing the number yourself with `Items.Write.Reserve(1)` does not establish the condition either.

If `Items.CheckQuantity` establishes `Positive`, give the number a name and check it:

```csharp
Ok(1)
    .Do(quantity => Items.CheckQuantity(quantity))
    .Then(quantity => Items.Write.Reserve(quantity))
```

If no step establishes the condition, Foam reports [FOAM403](./foam403.md) instead.

The [Conditions](../conditions/index.md) page explains where a check counts in branches, in loops and in groups of steps.

# What not to do

Do not remove `[Requires<Writable>]` to silence the error. If another rule allows the write, test that rule in the [method that proves the condition](../conditions/index.md#check-with-a-method).
