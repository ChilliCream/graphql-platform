---
title: "FOAM205"
metaTitle: "FOAM205: Step used as data - Foam"
description: "Step used as data: what this Foam build error means and how to fix it."
---

**Step used as data.** This is a build error.

# What you saw

```text wrap
'Steps.ReadTitle(id)' creates an unexecuted step in 'PreviewProject'. 'Map' treats the 'ReadTitle' as data. Compose the step instead of returning it as data: 'Steps.FindProject(Id).Then(id => Steps.ReadTitle(id))'. Do not wrap the step in Ok. See https://chillicream.com/docs/foam/diagnostics/foam205 or docs/diagnostics/foam205.md in the Foam package.
```

# Why it fires

A call to a step factory creates a step; it does not run it. If a projection, outcome, or resource argument treats the step as data, Foam cannot schedule that work or account for its failures. A `Failure` wrapped as data is also not a failure on the plan's path.

# How to fix it

Compile these declarations with one example at a time:

```csharp
using Foam;
using static Foam.Flow;

public sealed record ProjectMissing(int Id);
public sealed record TitleUnavailable(int Id);
public sealed record TitleStyle(string Prefix);

[Step]
public sealed partial record FindProject(int Id)
{
    private Result<int> Execute() => Id > 0 ? Ok(Id) : Error(new ProjectMissing(Id));
}

[Step]
public sealed partial record ReadTitle(int Id)
{
    private Result<string> Execute() => Ok($"Project {Id}");
}

[Step]
public sealed partial record LoadStyle
{
    private Result<TitleStyle> Execute() => Ok(new TitleStyle("Preview: "));
}

[Step]
public sealed partial record FormatTitle(string Title)
{
    private Result<string> Execute([Scoped] TitleStyle style) => Ok(style.Prefix + Title);
}
```

## A `Map` returns a step

`Map` returns the factory's step record as the successful value, not the title.

```csharp
using Foam;
using static Steps;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private IStep<ReadTitle> Execute() => FindProject(Id).Map(id => ReadTitle(id));
}
```

Use `Then` to run the second step and return its result.

```csharp
using Foam;
using static Steps;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private IStep<string> Execute() => FindProject(Id).Then(id => ReadTitle(id));
}
```

## A `Map` or `select` returns a `Result<T>`

`Map` treats the `Result<int>` as a value. It does not pass on the error or unwrap the success value.

```csharp
using Foam;
using static Foam.Flow;
using static Steps;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private IStep<Result<int>> Execute()
        => FindProject(Id).Map(id => id == 1 ? Ok(id) : Error(new ProjectMissing(id)));
}
```

FOAM205 says: “Use 'Then' instead of 'Map' to continue with the result.” The composition returns the `int` on success and passes on the error on failure.

```csharp
using Foam;
using static Foam.Flow;
using static Steps;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private IStep<int> Execute()
        => FindProject(Id).Then(id => id == 1 ? Ok(id) : Error(new ProjectMissing(id)));
}
```

If the result is in a query's `select`, the message says: “Use 'from' to continue with the result, then select its value.” Move the expression to a second `from` clause and select the value it binds.

## A projection hides a step behind another type

Foam can see a step through a cast, an `as` conversion, or an arm of `??`, `?:`, or `switch`. It also checks user-defined conversions that produce a step in a data position.

```csharp
using Foam;
using static Steps;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private IStep<object> Execute() => FindProject(Id).Map(id => id == 1 ? (object)ReadTitle(id) : "Preview");
}
```

Branch in `Then` instead. The title branch runs the step; the other branch returns a plain string as a success.

```csharp
using Foam;
using static Foam.Flow;
using static Steps;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private IStep<string> Execute() => FindProject(Id).Then<int, string>(id => id == 1 ? ReadTitle(id) : Ok("Preview"));
}
```

## A query `select` projects a step

`select` computes a value. It does not run the expression as a step.

```csharp
using Foam;
using static Steps;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private IStep<ReadTitle> Execute() => from id in FindProject(Id) select ReadTitle(id);
}
```

Use another `from` to run `ReadTitle`, then select its result.

```csharp
using Foam;
using static Steps;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private IStep<string> Execute() => from id in FindProject(Id) from title in ReadTitle(id) select title;
}
```

## A query `let` names a step instead of running it

`let` only stores the value of the expression. This query never reads the title.

```csharp
using Foam;
using static Steps;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private IStep<int> Execute() => from id in FindProject(Id) let work = new ReadTitle(id) select id;
}
```

Use `from` for the call even if the final `select` still returns the original value.

```csharp
using Foam;
using static Steps;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private IStep<int> Execute() => from id in FindProject(Id) from title in ReadTitle(id) select id;
}
```

## A value contains a guarded step

Foam cannot check a step's `[Requires]` condition when you create it or pass it on as data. For example, passing a stored `Rename` to `Ok` or to a leaf passes on the step, not its result. The same rule applies to a delegate that returns `Rename` and to a call or method group for a helper that declares `Rename` as its return type. Reading an input such as `stored.Project`, testing the step, or formatting it does not pass it on.

Foam does not look inside a container that already holds a step, a helper that returns it as `object` or `IStep<T>`, or a cast from `object` back to the step type.

Establish the [condition](../conditions/index.md), call the step with `from` or `Then`, and pass on its returned value instead.

```csharp
using Foam;
using static Foam.Flow;
using static Steps;

public sealed record Project(string Name, bool IsWritable);
public sealed record WriteDenied;
public sealed class Writable;

[Step]
public sealed partial record CanWrite([Ensures<Writable>] Project Project)
{
    private static bool IsWritable([Proves<Writable>] Project project) => project.IsWritable;

    private IStep<Unit> Execute() => IsWritable(Project) ? Ok() : Error(new WriteDenied());
}

[Step]
public sealed partial record Rename([Requires<Writable>] Project Project, string Name)
{
    private Project Execute() => Project with { Name = Name };
}

[Step]
public sealed partial record RenameProject(Project Project, string Name)
{
    private IStep<Project[]> Execute()
        => from project in Ok(Project)
           let work = new IStep<Project>[] { Rename(project, Name) }
           from renamed in work[0]
           select new[] { renamed };
}
```

Keep the other declarations. Check the project, call `Rename` with `from` (or `Then` in fluent code), and put the returned project in the array instead of putting the step there:

```csharp
using Foam;
using static Foam.Flow;
using static Steps;

[Step]
public sealed partial record RenameProject(Project Project, string Name)
{
    private IStep<Project[]> Execute()
        => from project in Ok(Project)
           where CanWrite(project)
           from renamed in Rename(project, Name)
           select new[] { renamed };
}
```

## A composition stores a step in a local

A local initializer such as `var work = ReadTitle(Id);` also creates work without running it. A statement before the composition's return can be rejected first with FOAM211. Return the call as the composition expression, or put it in `Then` if another step must run first.

## An `Ok` outcome wraps a step

`Ok(ReadTitle(Id))` succeeds with the `ReadTitle` record. This can happen in a leaf, at the top of a composition, or inside a continuation.

```csharp
using Foam;
using static Foam.Flow;
using static Steps;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private Result<ReadTitle> Execute() => Ok(ReadTitle(Id));
}
```

Return the step call as a composition. In a continuation, return the call directly from the lambda instead of wrapping it in `Ok`.

```csharp
using Foam;
using static Steps;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private IStep<string> Execute() => ReadTitle(Id);
}
```

## An `Error` outcome uses a step as the error

`Error` takes the error data itself, not work that would produce a value.

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private Result<string> Execute() => Error(new ReadTitle(Id));
}
```

Return the concrete error you intend to declare. If preparing the error requires another step, run that step in the composition before constructing the error.

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private Result<string> Execute() => Error(new TitleUnavailable(Id));
}
```

## A `Failure` becomes a success value

`Ok(Error(...))` reports success with a `Failure` payload instead of reporting the failure.

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private Result<Failure> Execute() => Ok(Error(new ProjectMissing(Id)));
}
```

In a leaf, return `Error(...)` directly. The return type still names the value the caller would receive on success.

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private Result<string> Execute() => Error(new ProjectMissing(Id));
}
```

## A `MapError` returns work instead of an error value

`MapError` translates a failure without running another step. A step returned directly from a `MapError` selector has its own diagnostic, [FOAM307](./foam307.md). Use `OrElse` when handling the failure requires running a step.

## A `Provide` resource is still a step

`Provide` runs its child. Its resource argument must already be the resource value, not the step that loads it.

```csharp
using Foam;
using static Foam.Flow;
using static Steps;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private IStep<string> Execute() => Provide<string, LoadStyle>(FormatTitle($"Project {Id}"), LoadStyle());
}
```

Run the resource step first with `Then`, then pass the successful value to `Provide`.

```csharp
using Foam;
using static Foam.Flow;
using static Steps;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private IStep<string> Execute() => LoadStyle().Then(style => Provide(FormatTitle($"Project {Id}"), style));
}
```

# What not to do

Do not wrap a step in `Ok` or cast it to `object`. Neither change runs the step. Use a composition operation to run it and pass its result onward. `[SuppressMessage]` has no effect on this error.

# Related

- [FOAM207: Direct execution inside composition](./foam207.md): work must run as part of the plan rather than through a direct execution call.
- [FOAM211: Statements before composition return](./foam211.md): a composition must return one expression.
- [Choose between a value and more work](../composition/then-do-map.md#map).
- [Manage resources with `Provide` and `Using`](../resources/index.md#using).
