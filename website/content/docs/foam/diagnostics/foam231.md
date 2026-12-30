---
title: "FOAM231"
metaTitle: "FOAM231: Step(...) in the wrong place - Foam"
description: "Where to declare and call a private Foam step, and how to fix a private step that the build cannot run in the plan."
---

**`Step(...)` in the wrong place.** FOAM231 is a build error for a private step declaration or call that Foam cannot run as part of the declaring composition.

# What you saw

```text wrap
'Step(...)' is not the whole body of a private method of a composition. Move it into one, such as 'private IStep<Client> CreateClient(Api api) => Step(...)', and call that method. See https://chillicream.com/docs/foam/diagnostics/foam231 or docs/diagnostics/foam231.md in the Foam package.
```

# Why it fires

`Step(...)` declares a leaf that belongs to one composition. The method takes the step's input values. The lambda takes any services or resources the leaf needs. Foam reads both when it builds the plan. The method must be private, and only the composition's plan can run it.

# How to fix it

## Step is not the whole body

Move `Step(...)` out of `Execute`, a query, a property or a helper and into its own private method. Return the call directly. Do not wrap it in a cast, add `!`, or split the method into partial declarations.

```csharp
using Foam;
using static Foam.Flow;

namespace Projects;

[Step]
public sealed partial record ReadProject(int Id)
{
    private IStep<int> Execute() => Step(() => Id);
}
```

```csharp
using Foam;
using static Foam.Flow;

namespace Projects;

[Step]
public sealed partial record ReadProject(int Id)
{
    private IStep<int> Execute() => ReadId(Id);

    private static IStep<int> ReadId(int id) => Step(() => id);
}
```

If you meant to call your own unrelated `Step` method, qualify the call with its declaring type so that C# does not pick `Foam.Flow.Step` from a `using static` import.

## The method is not private

Make the method `private`. If more than one composition needs the leaf, write a `[Step]` record and compose it through its factory.

## The method has type parameters

A private step cannot declare type parameters of its own. Declare a generic `[Step]` record instead.

## Another member has the same name

Give the private step a name of its own. Do not overload it or name it `Equals`, `Deconstruct` or `RunAsync`.

## The method takes a step

Pass values as inputs. If the method needs to run a step that its caller supplies, declare a `[Step]` wrapper instead.

## The method takes an input by reference

Remove `ref`, `in` or `out` from the input. The plan passes the input by value.

## The argument is not a lambda

Write the lambda directly in `Step(...)`. A method group, delegate variable or cast around a lambda hides the body or signature from Foam.

## A lambda parameter has no written type

Write the type of each lambda parameter, for example `Step((IProjectStore store) => store.Read(id))`. The type tells Foam which service to resolve when the step runs.

## The lambda takes more than eight services

Declare a `[Step]` record instead. Put its service parameters on the record's `Execute` method.

## The call is outside Execute

Call the private step directly from the composition's `Execute`. Do not call it from another private step's lambda, a property or any other helper. Write a `[Step]` record if another composition needs it.

## The call passes on the step as a value

Call the private step at a position that the plan runs, such as a `from` clause, `Then` continuation or the child of a wrapper. Do not hide the call in an array, tuple, object or delegate that some other code receives. If the step needs to travel as a value, use a `[Step]` record instead.

# Related

- [FOAM205: Step used as data](./foam205.md) covers a step used in a value projection such as `Map` or `let`.
- [FOAM405: Attribute for the other kind of step](./foam405.md) covers a scope requirement on a method that is not a step.
