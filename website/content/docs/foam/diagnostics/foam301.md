---
title: "FOAM301"
metaTitle: "FOAM301: Unclear leaf outcome - Foam"
description: "Unclear leaf outcome: what this Foam build error means and how to fix it."
---

**Unclear leaf outcome.** This is a build error.

# What you saw

```text wrap
'RecordProjectRead.Execute' returns an unclear outcome. Found 'default' on the 'expression body' path. Return an explicit Foam outcome: use 'Ok(value)' for success or 'Error(error)' for failure, with the actual payload. Do not return a default result. See https://chillicream.com/docs/foam/diagnostics/foam301 or docs/diagnostics/foam301.md in the Foam package.
```

# Why it fires

When a leaf returns `Result<T>`, including inside `Task` or `ValueTask`, Foam reads each return path to find its `Ok(value)`, `Ok()`, or `Error(error)` call. It follows conditional branches, switch arms and calls to private `Result<T>` methods declared on the same record. If a return in one of those methods is unclear, FOAM301 points to that return, not the call in `Execute`.

The build also reports FOAM301 at a call if the method selected after code generation can return an error that is missing from the generated contract. Give the argument an explicit type so C# selects the same overload before and after generation, or give the intended method its own name.

Foam does not follow results through variables, local functions, asynchronous helpers or methods on another type. Without an explicit outcome, Foam cannot tell which failures a composition must handle.

# How to fix it

## Drop an outcome through the return type

A leaf can lose an outcome by discarding its value, boxing it, or widening it to a broader reference type. Here `Task` can carry a `Task<Result<Unit>>`, but Foam treats a plain `Task` as completion without an outcome.

```csharp
using System.Threading.Tasks;
using Foam;
using static Foam.Flow;

public sealed record ProjectArchived;

[Step]
public sealed partial record CheckProjectArchive(bool Archived)
{
    private Task Execute() => Task.FromResult(Archived ? Error(new ProjectArchived()) : Ok());
}
```

```text wrap
'CheckProjectArchive.Execute' drops 'Error(new ProjectArchived())' because 'Execute' does not return a result. Write 'Task<Result<Unit>>' as the return type of 'Execute'. See https://chillicream.com/docs/foam/diagnostics/foam301 or docs/diagnostics/foam301.md in the Foam package.
```

Return `Task<Result<Unit>>` so the failure is part of the step's contract:

```csharp
using System.Threading.Tasks;
using Foam;
using static Foam.Flow;

public sealed record ProjectArchived;

[Step]
public sealed partial record CheckProjectArchive(bool Archived)
{
    private Task<Result<Unit>> Execute() => Task.FromResult(Archived ? Error(new ProjectArchived()) : Ok());
}
```

If you mean to ignore the result in a `void` expression body, use an explicit discard such as `_ = Write()`.

## Return a default result

A default `Result<T>` is not initialized. It is neither success nor failure.

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record RecordProjectRead
{
    private Result<Unit> Execute() => default;
}
```

If the operation succeeded without a value, return `Ok()`. If it failed, return `Error` with the actual error.

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record RecordProjectRead
{
    private Result<Unit> Execute() => Ok();
}
```

## Return the success value by itself

If `ReadTitle.Execute()` returns `Result<string>`, returning `Title` directly gives both FOAM301 and C# error CS0029. In this case FOAM301 says `Return the explicit Foam outcome: 'global::Foam.Flow.Ok(Title)'.` Return `Ok(Title)` with `using static Foam.Flow;` so the return expression marks the value as a success.

## Return a result stored in a variable

The `Ok` call is in the initializer, not on the return path. The same applies to a result stored in a field or passed in as an input.

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record ReadProjectTitle(string Title)
{
    private Result<string> Execute()
    {
        var result = Ok(Title.Trim());
        return result;
    }
}
```

Keep the value in the variable and call `Ok` at the return.

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record ReadProjectTitle(string Title)
{
    private Result<string> Execute()
    {
        var title = Title.Trim();
        return Ok(title);
    }
}
```

## Forward a result from another call

An awaited result is still a whole outcome from another method. Foam cannot tell what the catalog can return.

```csharp
using System.Threading.Tasks;
using Foam;
using static Foam.Flow;

public sealed record ProjectNotFound(int Id);

public interface IProjectCatalog
{
    Task<Result<string>> ReadTitleAsync(int id);
}

[Step]
public sealed partial record FetchProjectTitle(int Id)
{
    private async Task<Result<string>> Execute(IProjectCatalog catalog) => await catalog.ReadTitleAsync(Id);
}
```

Inspect the result and return each success or supported failure explicitly. This example expects only `ProjectNotFound` as a declared failure. Add an arm for each other error the catalog is expected to return.

```csharp
using System;
using System.Threading.Tasks;
using Foam;
using static Foam.Flow;

public sealed record ProjectNotFound(int Id);

public interface IProjectCatalog
{
    Task<Result<string>> ReadTitleAsync(int id);
}

[Step]
public sealed partial record FetchProjectTitle(int Id)
{
    private async Task<Result<string>> Execute(IProjectCatalog catalog)
    {
        var result = await catalog.ReadTitleAsync(Id);
        if (result.IsOk)
        {
            return Ok(result.Value);
        }

        return result.Error.Value switch
        {
            ProjectNotFound missing => Error(missing),
            _ => throw new InvalidOperationException("Unexpected catalog failure.")
        };
    }
}
```

## Wrap the outcome in a custom task factory

Foam looks inside the framework's `Task.FromResult` and `ValueTask.FromResult`, but not inside a same-named helper. The analyzer checks which method C# actually selected, so this can also happen when an import or a local type shadows the framework factory.

```csharp
using System.Threading.Tasks;
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record ReadCachedTitle(string Title)
{
    private ValueTask<Result<string>> Execute() => FromResult(Ok(Title));

    private static ValueTask<Result<string>> FromResult(Result<string> result)
        => ValueTask.FromResult(result);
}
```

Here the helper only wraps the result, so call the framework factory directly. The argument still has to show the explicit outcome.

```csharp
using System.Threading.Tasks;
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record ReadCachedTitle(string Title)
{
    private ValueTask<Result<string>> Execute() => ValueTask.FromResult(Ok(Title));
}
```

# What not to do

`[SuppressMessage]` has no effect on this error. Do not hide an unclear result inside `FromResult`. Even the framework factory cannot make a default or forwarded result explicit. Do not wrap a forwarded result's `Value` in `Ok` without checking `IsOk`: reading `Value` on a failure throws instead of returning the declared error.

# Related

- [FOAM302: Unknown error type](./foam302.md): Foam sees the failure path but cannot verify its concrete error type.
- [Declare failures where they happen](../writing-steps.md): how to make a leaf's outcomes visible to Foam.
