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

Foam requires a factory call or method group in a composition to identify one step. When multiple factories match, Foam cannot tell which step's conditions and declared errors to use in the plan. This can happen even when C# can select an overload or find a closer import.

# How to fix it

## Two static imports expose the same name

Use these declarations with either version of `Request` below:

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

The bare `Load` matches both factories, even though the archive import is closer. This also applies when one import is global or the factories come from referenced assemblies.

```csharp
using Foam;
using static Catalog.Steps;

namespace App;

using static Archive.Steps;

[Step]
public sealed partial record Request(int Id)
{
    private IStep<string> Execute() => Load(Id);
}
```

If you want the archive lookup, call `Archive.Steps.Load` directly. Use `Catalog.Steps.Load` for the catalog lookup.

```csharp
using Foam;

namespace App;

[Step]
public sealed partial record Request(int Id)
{
    private IStep<string> Execute() => Archive.Steps.Load(Id);
}
```

## A factory name has more than one generic arity

Use these declarations with either version of `Request` below:

```csharp
using Foam;

namespace Labels;

[Step]
public sealed partial record Adjust(IStep<int> Next)
{
    private IStep<int> Execute() => Next.Map(value => value + 1);
}

[Step]
public sealed partial record Adjust<T>(IStep<T> Next)
{
    private IStep<T> Execute() => Next.Map(value => value);
}
```

`Steps.Adjust` is already qualified, but both records are in the same namespace. The call does not say how many type arguments the factory takes.

```csharp
using Foam;

namespace Labels;

[Step]
public sealed partial record Request(int Id)
{
    private IStep<int> Execute() => Steps.Adjust(Flow.Ok(Id));
}
```

To select `Adjust<T>`, write its type argument. To select the non-generic record, use its positional constructor, `new Adjust(Flow.Ok(Id))`.

```csharp
using Foam;

namespace Labels;

[Step]
public sealed partial record Request(int Id)
{
    private IStep<int> Execute() => Steps.Adjust<int>(Flow.Ok(Id));
}
```

## A continuation names an ambiguous method group

A method group passes a factory by name rather than calling it. Using the `Catalog` and `Archive` declarations from the first example, the bare `Load` still matches both factories.

```csharp
using Foam;
using static Catalog.Steps;

namespace App;

using static Archive.Steps;

[Step]
public sealed partial record Request(int Id)
{
    private IStep<string> Execute() => Flow.Ok(Id).Then(Load);
}
```

Qualify the method group, just as you would for a direct call. If the factory name has several generic arities, include the needed type arguments or use a lambda that constructs the intended record.

```csharp
using Foam;

namespace App;

[Step]
public sealed partial record Request(int Id)
{
    private IStep<string> Execute() => Flow.Ok(Id).Then(Archive.Steps.Load);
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
    public sealed partial record Label(IStep<string> Next)
    {
        private IStep<string> Execute() => Next.Map(title => $"Archived: {title}");
    }
}
```

Both namespace imports make a `Label` extension visible to Foam, even though C# finds the archive extension in the closer scope.

```csharp
using Catalog;
using Foam;

namespace App;

using Archive;

[Step]
public sealed partial record Request(string Title)
{
    private IStep<string> Execute() => Flow.Ok(Title).Label();
}
```

Use the intended wrapper's qualified `Steps` factory and pass the child as its first argument. If same-named wrappers differ by generic arity, you can also select a generic wrapper by writing its type arguments on the extension call.

```csharp
using Foam;

namespace App;

[Step]
public sealed partial record Request(string Title)
{
    private IStep<string> Execute() => Archive.Steps.Label(Flow.Ok(Title));
}
```

# What not to do

Do not reorder imports or move one into a closer scope to make C# prefer it. Foam can still see both candidates. If the conflict is between different generic arities, changing just the argument types does not remove the extra candidate.

# Related

- [FOAM210: Unknown step](./foam210.md): no visible factory matches.
- [FOAM206: Unexpected operation binding](./foam206.md): C# selects a different operation from the one Foam analyzed.
- [Run a step on its own](../running-steps.md#run-a-step-in-a-script-or-a-test): find a generated factory in the step's namespace.
