---
title: "FOAM202"
metaTitle: "FOAM202: Ambiguous step call - Foam"
description: "Ambiguous step call: what this Foam build error means and how to fix it."
---

**Ambiguous step call.** This is a build error.

# What you saw

```text wrap
'Load(Id)' in 'App.Request' matches multiple steps. Candidates: 'Archive.Load', 'Catalog.Load'. Name the intended factory explicitly: 'global::Archive.Steps.Load(Id)', 'global::Catalog.Steps.Load(Id)'. Do not rely on import order. See https://chillicream.com/docs/foam/diagnostics/foam202 or docs/diagnostics/foam202.md in the Foam package.
```

# Why it fires

Steps with the same name in different namespaces are overloads, and Foam uses the one that C# picks. The arguments decide, including between a generic and a non-generic step, and an import inside the namespace hides one at the top of the file.

Foam reports FOAM202 when that does not lead to a single step: the arguments fit two steps equally well, or the call has a form in which Foam cannot follow the choice. It then does not know whose conditions and declared errors belong in the plan. For a call that fits two steps equally well, the C# compiler can report `CS0121` too.

# How to fix it

## Two steps take the same inputs

Use these declarations with each version of `Request` below:

```csharp
using Foam;

namespace Catalog
{
    [Step]
    public sealed partial record Load(int Id)
    {
        private Result<string> Execute() => Flow.Ok($"Catalog item {Id}");
    }
}

namespace Archive
{
    [Step]
    public sealed partial record Load(int Id)
    {
        private Result<string> Execute() => Flow.Ok($"Archived item {Id}");
    }
}
```

Both imports are in the same place and both steps take an `int`, so nothing tells them apart. Two `global using static` lines, or a global one next to one at the top of the file, count as the same place too.

```csharp
using Foam;
using static Archive.Steps;
using static Catalog.Steps;

namespace App;

[Step]
public sealed partial record Request(int Id)
{
    private IStep<string> Execute() => Load(Id);
}
```

Name the namespace of the step you want. `Archive.Steps.Load` reads from the archive, `Catalog.Steps.Load` from the catalog.

```csharp
using Foam;

namespace App;

[Step]
public sealed partial record Request(int Id)
{
    private IStep<string> Execute() => Archive.Steps.Load(Id);
}
```

The same applies when you pass the step by name instead of calling it:

```csharp
using Foam;
using static Archive.Steps;
using static Catalog.Steps;

namespace App;

[Step]
public sealed partial record Request(int Id)
{
    private IStep<string> Execute() => Flow.Ok(Id).Then(Load);
}
```

```csharp
using Foam;

namespace App;

[Step]
public sealed partial record Request(int Id)
{
    private IStep<string> Execute() => Flow.Ok(Id).Then(Archive.Steps.Load);
}
```

## An argument fits both steps

Use these declarations with either version of `Request` below:

```csharp
using Foam;

namespace Catalog
{
    [Step]
    public sealed partial record Find(string Title)
    {
        private Result<string> Execute() => Flow.Ok(Title ?? "Any title");
    }
}

namespace Archive
{
    [Step]
    public sealed partial record Find(int? Year)
    {
        private Result<string> Execute() => Flow.Ok($"Archived in {Year}");
    }
}
```

The inputs have different types, but `null` converts to both of them.

```csharp
using Foam;
using static Archive.Steps;
using static Catalog.Steps;

namespace App;

[Step]
public sealed partial record Request
{
    private IStep<string> Execute() => Find(null);
}
```

Give the argument a type, or name the namespace of the step. An argument of type `dynamic` needs the same: its type is only known at run time.

```csharp
using Foam;
using static Archive.Steps;
using static Catalog.Steps;

namespace App;

[Step]
public sealed partial record Request
{
    private IStep<string> Execute() => Find((int?)null);
}
```

## Two wrappers expose the same extension name

Use these declarations with either version of `Request` below:

```csharp
using Foam;

namespace Catalog
{
    [Step]
    public sealed partial record Label(IStep<string> Next)
    {
        private IStep<string> Execute() => Next.Map(title => $"Current: {title}");
    }
}

namespace Archive
{
    [Step]
    public sealed partial record Label(IStep<string> Next, int Year)
    {
        private IStep<string> Execute() => Next.Map(title => $"Archived in {Year}: {title}");
    }
}
```

Foam does not choose between wrappers that you call as an extension method, even though only one `Label` fits here.

```csharp
using Archive;
using Catalog;
using Foam;

namespace App;

[Step]
public sealed partial record Request(string Title)
{
    private IStep<string> Execute() => Flow.Ok(Title).Label(2024);
}
```

Call the factory of the wrapper and pass the child as its first argument. With both `Steps` classes imported, the arguments choose the wrapper.

```csharp
using Foam;
using static Archive.Steps;
using static Catalog.Steps;

namespace App;

[Step]
public sealed partial record Request(string Title)
{
    private IStep<string> Execute() => Label(Flow.Ok(Title), 2024);
}
```

If the wrappers have a different number of type parameters, you can also keep the extension method and write its type arguments.

## You pass the step by name and one of the steps is in a referenced project

A call like `Load(Id)` picks its step by the arguments, also when one `Load` is in your project and the other one is in a referenced project. When you pass the step by name, as in `Flow.Ok(Id).Then(Load)`, Foam can report FOAM202 although C# picks one step.

Foam reads your code before the factories of your own project exist, so C# can only find the step of the referenced project at that point. If the values of the steps have different types, Foam has to work out the right one itself. For a step passed by name, it can do that only if the right step is in your project and has no type parameters. Otherwise, write the call as a lambda, `Then(id => Load(id))`. You can also name the namespace of the step, as in `Then(Archive.Steps.Load)`, unless the step is in your project and has type parameters.

## A helper method has the name of the step

If you import a helper method that has the name of the step and returns an `IStep<T>` with another value type, name the namespace of the step, for example `Archive.Steps.Load(Id)`, or rename the helper.

# What not to do

Do not move one import into a closer scope to silence the error. The closer import then wins for every call in that namespace, also for calls that need the other step. Keep all `using static` lines for steps in one place, best as `global using static` in one file.

# Related

- [Steps with the same name](../composition/index.md#steps-with-the-same-name): how a call picks its step.
- [FOAM210: Unknown step](./foam210.md): no visible factory matches.
- [FOAM206: Unexpected operation binding](./foam206.md): C# selects a different operation from the one Foam analyzed.
- [Run a step on its own](../running-steps.md#run-a-step-in-a-script-or-a-test): find a generated factory in the step's namespace.
