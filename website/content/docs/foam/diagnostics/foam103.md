---
title: "FOAM103"
metaTitle: "FOAM103: Invalid Execute result signature - Foam"
description: "Invalid Execute result signature: what this Foam build error means and how to fix it."
---

**Invalid Execute result signature.** This is a build error.

# What you saw

```text wrap
'PreviewProject.Execute' has an unsupported signature. Found 'Foam.IStep<int> Execute(System.Threading.CancellationToken cancellationToken)'. Use 'Foam.IStep<int> Execute()'. Do not add execution parameters to an 'IStep<T>' composition. See https://chillicream.com/docs/foam/diagnostics/foam103 or docs/diagnostics/foam103.md in the Foam package.
```

# Why it fires

A composition declares a parameterless `IStep<T> Execute()` and describes its plan in one expression. A leaf returns a value directly or returns nothing (`Unit` in the plan). It can use `Task` or `ValueTask` for asynchronous work. It returns `Result<T>` (directly or inside one task) only if it can report a Foam failure.

# How to fix it

## The composition takes execution parameters

Remove the execution parameters. Use positional record inputs for values the plan needs, and put work that needs runtime services or a cancellation token in a leaf.

```csharp
using System.Threading;
using Foam;

[Step]
public sealed partial record PreviewProject(int Number)
{
    private IStep<int> Execute(CancellationToken cancellationToken) => Flow.Ok(Number).Map(number => number + 1);
}
```

```csharp
using Foam;

[Step]
public sealed partial record PreviewProject(int Number)
{
    private IStep<int> Execute() => Flow.Ok(Number).Map(number => number + 1);
}
```

## The composition returns a task of a step

Remove `Task` or `ValueTask` from the composition's return type and return the plan expression directly. If any work needs to await, move it to an async leaf and call that leaf from the plan.

```csharp
using System.Threading.Tasks;
using Foam;

[Step]
public sealed partial record PreviewProject(int Number)
{
    private Task<IStep<int>> Execute() => Task.FromResult<IStep<int>>(Flow.Ok(Number).Map(number => number + 1));
}
```

```csharp
using Foam;

[Step]
public sealed partial record PreviewProject(int Number)
{
    private IStep<int> Execute() => Flow.Ok(Number).Map(number => number + 1);
}
```

## The composition names a concrete step type

Declare `IStep<T>` with the called step's success type. Return the plan directly, without wrapping it in a task.

```csharp
using Foam;
using static Steps;

[Step]
public sealed partial record ReadProjectNumber(int Number)
{
    private int Execute() => Number;
}

[Step]
public sealed partial record PreviewProject(int Number)
{
    private ReadProjectNumber Execute() => ReadProjectNumber(Number);
}
```

In `PreviewProject`, use the interface as the return type:

```csharp
private IStep<int> Execute() => ReadProjectNumber(Number);
```

## The leaf uses `async void`

Use `async ValueTask` for asynchronous work that has no value. Foam awaits the work and passes `Unit` to the next step. For synchronous work with no value, use ordinary `void`.

```csharp
using System.Threading.Tasks;
using Foam;

[Step]
public sealed partial record Flush(Task Pending)
{
    private async void Execute() => await Pending;
}
```

```csharp
using System.Threading.Tasks;
using Foam;

[Step]
public sealed partial record Flush(Task Pending)
{
    private async ValueTask Execute() => await Pending;
}
```

## The leaf returns a nested task

Expose one task. Await the outer operation and then await the inner task in `Execute`. For a private step, do this in the `Step(...)` lambda and use the awaited value type in `IStep<T>`.

```text wrap
'ReadNumber.Execute' has an unsupported signature. Found 'System.Threading.Tasks.Task<System.Threading.Tasks.Task<int>> Execute()'. Use 'System.Threading.Tasks.Task<int> Execute()'. Return one task and await any inner task in Execute. See https://chillicream.com/docs/foam/diagnostics/foam103 or docs/diagnostics/foam103.md in the Foam package.
```

```csharp
using System.Threading.Tasks;
using Foam;

[Step]
public sealed partial record ReadNumber(Task<Task<int>> Pending)
{
    private Task<Task<int>> Execute() => Pending;
}
```

```csharp
using System.Threading.Tasks;
using Foam;

[Step]
public sealed partial record ReadNumber(Task<Task<int>> Pending)
{
    private async Task<int> Execute() => await (await Pending);
}
```

## The return cannot be a plan value

Return an ordinary value instead of a reference, pointer, or ref-like value. For example, copy a `Span<T>` to an array if the next step needs its contents.

# What not to do

Do not add execution parameters to an `IStep<T>` composition, even as optional parameters. The generator needs a parameterless method to read the plan; runtime parameters belong on the leaf that uses them.

# Related

- [FOAM102: Invalid Execute member](./foam102.md): Foam cannot find one supported instance `Execute` member.
- [Build on the Foam example](../first-step.md): declare steps and compose them.
