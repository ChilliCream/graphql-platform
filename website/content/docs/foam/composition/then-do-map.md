---
title: "Then, Do and Map"
description: "Run Foam steps one after the other, keep the value a later step needs, and compute new values between steps."
---

These three functions connect the steps of an operation. They differ in the value that the next step receives:

| Function        | What it does                            | The next step receives   |
| --------------- | --------------------------------------- | ------------------------ |
| [`Then`](#then) | Runs a step                             | The value of that step   |
| [`Do`](#do)     | Runs a step                             | The same value as before |
| [`Map`](#map)   | Computes a value without running a step | The computed value       |

# Then

`Then` runs the next step after the current one succeeds and passes it the value. In LINQ, `from` does the same. For the last step, use `select` if you only need to return its value.

This example loads a project and then counts its members:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
select Projects.CountMembers(project.Id)
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Then(project => Projects.CountMembers(project.Id))
```

</Fluent>
</SyntaxTabs>

The operation returns the value of the last step, here the number of members. To run a step without replacing the current value, use [`Do`](#do).

If `Projects.GetById` returns an expected error, `Projects.CountMembers` does not run and the error becomes the result of the operation.

Pass a lambda to `Then` because C# reads `.Then(Projects.SendRenameMail)` as a record type instead of a method (CS0119):

```csharp
Projects.GetById(Id)
    .Then(project => Projects.SendRenameMail(project))
```

With `using static ProjectTracker.ProjectsExtensions;`, the short form `.Then(SendRenameMail)` also works.

## Use an earlier value

The result of an operation can use the values of several steps, but the two styles keep those values available in different ways.

This example returns a string with the project's name and its number of members.

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
from members in Projects.CountMembers(project.Id)
select $"{project.Name}, {members} members"
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Then(project => Projects.CountMembers(project.Id)
        .Map(members => $"{project.Name}, {members} members"))
```

</Fluent>
</SyntaxTabs>

In LINQ, every name you introduce with `from` stays available until `select`.

In a fluent chain, each lambda receives only the current value. `Then` and `Map` replace that value, while `Do` keeps it. After `Projects.CountMembers`, the current value is the number of members, not the project. The `Map` call is inside the lambda that receives `project`, so it can use both `project` and `members`.

## Run a step that needs no value

`Then` also accepts a step directly, without a lambda. `Calls.LogStart` in this example writes a log message and returns no value, so there is nothing to pass on:

<SyntaxTabs>
<Linq>

```csharp
from _ in Calls.LogStart("Load project")
select Projects.GetById(Id)
```

</Linq>
<Fluent>

```csharp
Calls.LogStart("Load project")
    .Then(Projects.GetById(Id))
```

</Fluent>
</SyntaxTabs>

`Projects.GetById` still runs only after `Calls.LogStart` has succeeded. Its input, however, is read when the chain is built. Use a lambda, as in `.Then(_ => Projects.GetById(Id))`, if an input has to be read after the previous step has run.

# Do

`Do` runs a step and keeps the current value. In LINQ, `where` accepts any step that returns no value, but reads like a filter. Use it for checks only. For an action such as sending a notification, use `from _ in` and select the value you want to keep.

This example checks a project, renames it and then notifies its owner:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
where Projects.CanWrite(project)
from renamed in Projects.Write.Rename(project, Name)
from _ in Projects.NotifyOwner(renamed)
select renamed
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Do(project => Projects.CanWrite(project))
    .Then(project => Projects.Write.Rename(project, Name))
    .Do(renamed => Projects.NotifyOwner(renamed))
```

</Fluent>
</SyntaxTabs>

After `Projects.CanWrite`, the loaded project continues to `Projects.Write.Rename`. After `Projects.NotifyOwner`, the renamed project is still the current value, so the operation returns it.

Because `_` is a range variable and can be declared only once in a query, chain two actions in one clause: `from _ in Calls.LogStart("Notify").Then(Projects.NotifyOwner(project))`.

If a step inside `Do` returns an expected error, the operation stops with that error. By the time `Projects.NotifyOwner` runs, the new name is already saved. If the notification fails, Foam does not undo the rename.

To send the notification only in some cases, use [`When`](./when-and-switch.md#when).

## Use Do for steps without a value

`Do` drops the value of the step it runs. If that step returns one, the build shows the warning [FOAM208](../diagnostics/foam208.md), because a later step may need it. In LINQ, `where` does not accept such a step at all.

In this example, `Projects.Copy` saves a copy of a project and returns the copy. With `Do`, the operation returns the original project instead:

<DoDont>
<Dont title="Drops the copy (FOAM208)">

```csharp
Projects.GetById(Id)
    .Do(project => Projects.Copy(project))
```

</Dont>
<Do title="Returns the copy">

```csharp
Projects.GetById(Id)
    .Then(project => Projects.Copy(project))
```

</Do>
</DoDont>

# Map

`Map` computes a new value from the current one without running a step. In LINQ, `select` does this for the value the operation returns.

This operation loads a project and returns only its name:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
select project.Name
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Map(project => project.Name)
```

</Fluent>
</SyntaxTabs>

If `Projects.GetById` returns an expected error, nothing is computed and the error becomes the result of the operation.

## Compute a value for a later step

In LINQ, `let` computes a value in the middle of a query. This example builds the name for a copy, and `Projects.Write.Add` then saves a new project with that name:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
let copyName = $"{project.Name} (copy)"
select Projects.Write.Add(copyName, Owner)
```

</Linq>
<Fluent>

```csharp
Projects.GetById(Id)
    .Map(project => $"{project.Name} (copy)")
    .Then(copyName => Projects.Write.Add(copyName, Owner))
```

</Fluent>
</SyntaxTabs>

After `let`, the later lines can use both `project` and `copyName`. After `Map`, the next lambda receives only the new name. See [Use an earlier value](#use-an-earlier-value) for a way to keep both.

If a later step [requires a condition](../conditions/index.md) on the computed value, check the value under its new name. A check on `project` does not count for a copy made with `project with { ... }`. [Check a changed copy](../conditions/losing-a-condition.md#check-a-changed-copy) shows an example.

## Use several statements

When a calculation takes several statements, give the `Map` lambda a body in braces. This works because the lambda computes a value and does not choose a step:

```csharp
Projects.GetById(Id)
    .Map(project =>
    {
        var words = project.Name.Split(' ');
        return words.Length;
    })
```

## Run a step with Then

Returning a step from `Map` does not run it. The operation would return the step itself instead of its value, so the build fails with [FOAM205](../diagnostics/foam205.md). Use [`Then`](#then) to run the step:

<DoDont>
<Dont title="Returns a step that never runs (FOAM205)">

<SyntaxTabs>
<Fluent>

```csharp
Projects.GetById(Id)
    .Map(project => Projects.CountMembers(project.Id))
```

</Fluent>
</SyntaxTabs>

</Dont>
<Do title="Runs the step and returns its value">

<SyntaxTabs>
<Fluent>

```csharp
Projects.GetById(Id)
    .Then(project => Projects.CountMembers(project.Id))
```

</Fluent>
</SyntaxTabs>

</Do>
</DoDont>

In a query, `select` runs a step that it holds and returns the value of that step. The two queries below do the same. Prefer the first unless another line needs `members`:

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
select Projects.CountMembers(project.Id)
```

</Linq>
</SyntaxTabs>

<SyntaxTabs>
<Linq>

```csharp
from project in Projects.GetById(Id)
from members in Projects.CountMembers(project.Id)
select members
```

</Linq>
</SyntaxTabs>

`select` also runs `Ok(step)` or a branch that returns a step or an inline result. A bare `select Ok(members)` fails with [FOAM205](../diagnostics/foam205.md). Write `select members`.
