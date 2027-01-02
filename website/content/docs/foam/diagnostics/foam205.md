---
title: "FOAM205"
metaTitle: "FOAM205: Step used as data - Foam"
description: "Step used as data: what this Foam build error means and how to fix it."
---

**Step used as data.** This is a build error.

# What you saw

```text wrap
'Projects.ReadTitle(id)' creates an unexecuted step in 'PreviewProject'. 'Map' treats the 'Projects.ReadTitle' as data. Compose the step instead of returning it as data: 'Projects.Find(Id).Then(id => Projects.ReadTitle(id))'. See https://chillicream.com/docs/foam/diagnostics/foam205 or docs/diagnostics/foam205.md in the Foam package.
```

# Why it fires

A call to a step factory creates a step; it does not run it. If a projection, outcome, or resource argument treats the step as data, Foam cannot schedule that work or account for its failures. A `Failure` wrapped as data is also not a failure on the plan's path.

When an outcome returns a guarded step as data, Foam names the required condition. This includes outcomes returned by leaves and their private methods. Run the check and the guarded step in a composition, and return the value the step produces.

# How to fix it

Compile these declarations with one example at a time:

```csharp
using Foam;
using static Foam.Flow;

public sealed record ProjectMissing(int Id);
public sealed record TitleUnavailable(int Id);
public sealed record TitleStyle(string Prefix);

public static partial class Projects
{
    [Step]
    public sealed partial record Find(int Id)
    {
        private Result<int> Execute() => Id > 0 ? Ok(Id) : Error(new ProjectMissing(Id));
    }
}

public static partial class Projects
{
    [Step]
    public sealed partial record ReadTitle(int Id)
    {
        private Result<string> Execute() => Ok($"Project {Id}");
    }
}

public static partial class Projects
{
    [Step]
    public sealed partial record LoadStyle
    {
        private Result<TitleStyle> Execute() => Ok(new TitleStyle("Preview: "));
    }
}

public static partial class Projects
{
    [Step]
    public sealed partial record FormatTitle(string Title)
    {
        private Result<string> Execute([Scoped] TitleStyle style) => Ok(style.Prefix + Title);
    }
}
```

## A `Map` returns a step

`Map` returns the factory's step record as the successful value, not the title.

```csharp
using Foam;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private IStep<Projects.ReadTitle> Execute() => Projects.Find(Id).Map(id => Projects.ReadTitle(id));
}
```

Use `Then` to run the second step and return its result.

```csharp
using Foam;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private IStep<string> Execute() => Projects.Find(Id).Then(id => Projects.ReadTitle(id));
}
```

## A `Map` wraps a step in `Ok`

`Projects.Find(Id).Map(id => Ok(Projects.ReadTitle(id)))` fails because `Map` treats the result as data. Write `Projects.Find(Id).Then(id => Projects.ReadTitle(id))` to run `Projects.ReadTitle` and return the title.

## A `Map` or `select` returns a `Result<T>`

`Map` treats the `Result<int>` as a value. It does not pass on the error or unwrap the success value.

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private IStep<Result<int>> Execute()
        => Projects.Find(Id).Map(id => id == 1 ? Ok(id) : Error(new ProjectMissing(id)));
}
```

FOAM205 says: “Use 'Then' instead of 'Map' to continue with the result.” The composition returns the `int` on success and passes on the error on failure.

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private IStep<int> Execute()
        => Projects.Find(Id).Then(id => id == 1 ? Ok(id) : Error(new ProjectMissing(id)));
}
```

A query's `select` can run a step, `Ok(step)`, a private `Result<T>` method, or a branch that returns a step or an inline result. A bare `select Ok(id)` has no step to run. Write `select id`.

To use the value from a private `Result<T>` method, compose the call first with `from` or `Then`. For example, replace `Map(id => Find(id).IsOk)` with `Then(id => Find(id)).Map(_ => true)`. The plan passes on a failure rather than treating it as a successful `false`.

## A projection hides a step behind another type

Foam can see a step through a cast, an `as` conversion, or an arm of `??`, `?:`, or `switch`. It also checks user-defined conversions that produce a step in a data position.

```csharp
using Foam;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private IStep<object> Execute() => Projects.Find(Id).Map(id => id == 1 ? (object)Projects.ReadTitle(id) : "Preview");
}
```

Branch in `Then` instead. The title branch runs the step; the other branch returns a plain string as a success.

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private IStep<string> Execute() => Projects.Find(Id).Then<int, string>(id => id == 1 ? Projects.ReadTitle(id) : Ok("Preview"));
}
```

## A query `let` names a step instead of running it

`let` only stores the value of the expression. This query never reads the title.

```csharp
using Foam;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private IStep<int> Execute() => from id in Projects.Find(Id) let work = new Projects.ReadTitle(id) select id;
}
```

Use `from` for the call even if the final `select` still returns the original value.

```csharp
using Foam;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private IStep<int> Execute() => from id in Projects.Find(Id) from title in Projects.ReadTitle(id) select id;
}
```

## A value contains a guarded step

Foam cannot check a step's `[Requires]` condition when you create it or pass it on as data. For example, passing a stored `Projects.Write.Rename` to a leaf passes on the step, not its result. The same rule applies to a delegate that returns `Projects.Write.Rename` and to a call or method group for a helper that declares `Projects.Write.Rename` as its return type. Reading an input such as `stored.Project`, testing the step, or formatting it does not pass it on.

Foam does not recover a guarded step's contract from a helper that returns it as `object` or `IStep<T>`, or from a cast from `object` back to the step type.

FOAM205 also reports a `Task<T>` or `ValueTask<T>` that directly carries a step as data. Return the step itself and run it with `from` or `Then`; awaiting the task only gives you the step, not its result. Foam does not check whether the steps in a collection are run, so run them with [`ForEach`](../composition/for-each.md).

Establish the [condition](../conditions/index.md), call the step with `from` or `Then`, and pass on its returned value instead.

```csharp
using Foam;
using static Foam.Flow;

public sealed record Project(string Name, bool IsWritable);
public sealed record WriteDenied;
public sealed class Writable;

public static partial class Projects
{
    [Step]
    public sealed partial record CanWrite([Ensures<Writable>] Project Project)
    {
        private static bool IsWritable([Proves<Writable>] Project project) => project.IsWritable;

        private IStep<Unit> Execute() => IsWritable(Project) ? Ok() : Error(new WriteDenied());
    }
}

public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public sealed partial record Rename([Requires<Writable>] Project Project, string Name)
        {
            private Project Execute() => Project with { Name = Name };
        }
    }
}

[Step]
public sealed partial record RenameProject(Project Project, string Name)
{
    private IStep<Project[]> Execute()
        => from project in Ok(Project)
           let work = new IStep<Project>[] { Projects.Write.Rename(project, Name) }
           from renamed in work[0]
           select new[] { renamed };
}
```

Keep the other declarations. Check the project, call `Projects.Write.Rename` with `from` (or `Then` in fluent code), and put the returned project in the array instead of putting the step there:

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record RenameProject(Project Project, string Name)
{
    private IStep<Project[]> Execute()
        => from project in Ok(Project)
           where Projects.CanWrite(project)
           from renamed in Projects.Write.Rename(project, Name)
           select new[] { renamed };
}
```

## A composition tries to run a stored lookup

A lookup with `[return: Requires<T>]` must be called inside the composition so Foam can check what happens to its result. If the composition tries to run an already-created lookup from an input, field, property, or collection item, Foam reports FOAM205. Pass the lookup's input values to the composition instead. Call the lookup there, then check its result before returning that value.

If outside code converts the guarded lookup to `IStep<T>`, Foam reports [FOAM410](./foam410.md) at the conversion, before the composition receives it.

A handwritten step with `RequiresResult` in `[StepContract]` can also trigger FOAM205. Moving the call alone does not make Foam check its result: a composition does not read a handwritten contract from the same project ([FOAM224](./foam224.md)). Declare the step with `[Step]` or move it to a referenced project before composing the check.

## A composition stores a step in a local

A local initializer such as `var work = Projects.ReadTitle(Id);` also creates work without running it. A statement before the composition's return can be rejected first with FOAM211. Return the call as the composition expression, or put it in `Then` if another step must run first.

## An `Ok` outcome wraps a step

`Ok(Projects.ReadTitle(Id))` needs a composition to run `Projects.ReadTitle`. In a leaf, the build reports FOAM205 because nothing runs the step.

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private Result<string> Execute() => Ok(Projects.ReadTitle(Id));
}
```

Make `PreviewProject` a composition and return `Projects.ReadTitle(Id)` directly.

```csharp
using Foam;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private IStep<string> Execute() => Projects.ReadTitle(Id);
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
    private Result<string> Execute() => Error(new Projects.ReadTitle(Id));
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

[Step]
public sealed partial record PreviewProject(int Id)
{
    private IStep<string> Execute() => Provide<string, Projects.LoadStyle>(Projects.FormatTitle($"Project {Id}"), Projects.LoadStyle());
}
```

Run the resource step first with `Then`, then pass the successful value to `Provide`.

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record PreviewProject(int Id)
{
    private IStep<string> Execute() => Projects.LoadStyle().Then(style => Provide(Projects.FormatTitle($"Project {Id}"), style));
}
```

# What not to do

Casting a step to `object` does not run it. `Ok(step)` only runs the step where the composition can run it directly. Use a composition operation to run the step and pass its result onward. `[SuppressMessage]` has no effect on this error.

# Related

- [FOAM207: Direct execution inside composition](./foam207.md): work must run as part of the plan rather than through a direct execution call.
- [FOAM211: Statements before composition return](./foam211.md): a composition must return one expression.
- [Choose between a value and more work](../composition/then-do-map.md#map).
- [Manage resources with `Provide` and `Using`](../resources/index.md#using).
