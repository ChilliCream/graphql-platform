---
title: "Rules for Execute"
description: "What the Execute method of a Foam operation can contain, and which build message you get for code that Foam cannot follow."
---

The `Execute` method of an operation returns a single expression, either after `=>` or in a `return` statement with no other statements inside the braces.

Foam reads this expression at build time to follow every possible path through the operation. This allows it to work out which errors the steps can return and whether a required check is missing.

A short calculation such as `Name.Trim()` can go directly into the argument of a step. Both versions below remove spaces around the new name before renaming the project, but only the second one builds:

<DoDont>
<Dont title="Has a statement before return (FOAM211)">

<SyntaxTabs>
<Linq>

```csharp
private IStep<Project> Execute()
{
    var name = Name.Trim();
    return from project in Projects.GetById(Id)
           where Projects.CanWrite(project)
           select Projects.Write.Rename(project, name);
}
```

</Linq>
<Fluent>

```csharp
private IStep<Project> Execute()
{
    var name = Name.Trim();
    return Projects.GetById(Id)
        .Do(project => Projects.CanWrite(project))
        .Then(project => Projects.Write.Rename(project, name));
}
```

</Fluent>
</SyntaxTabs>

</Dont>
<Do title="Returns a single expression">

<SyntaxTabs>
<Linq>

```csharp
private IStep<Project> Execute()
    => from project in Projects.GetById(Id)
       where Projects.CanWrite(project)
       select Projects.Write.Rename(project, Name.Trim());
```

</Linq>
<Fluent>

```csharp
private IStep<Project> Execute()
    => Projects.GetById(Id)
        .Do(project => Projects.CanWrite(project))
        .Then(project => Projects.Write.Rename(project, Name.Trim()));
```

</Fluent>
</SyntaxTabs>

</Do>
</DoDont>

A lambda that chooses the next step, such as one passed to `Then`, `Do` or `ForEach`, cannot have a body enclosed in braces at all. A `Map` lambda can have a body enclosed in braces because it only computes a value and does not choose a step.

Anything that does not fit into one expression, such as a loop that calls a service, belongs in a [leaf](../writing-steps.md). That is a step that does work itself, and it can use any C# code.

# What the build reports

This table lists code that causes an error or a warning in an operation. Each link leads to an example and its fix. A leaf can be `async` and take services as parameters.

| In an operation                                                   | Build message                        |
| ----------------------------------------------------------------- | ------------------------------------ |
| A statement before `return`                                       | [FOAM211](../diagnostics/foam211.md) |
| A `{ }` body in a lambda that picks steps                         | [FOAM201](../diagnostics/foam201.md) |
| `throw` in a branch (throw in a leaf instead)                     | [FOAM201](../diagnostics/foam201.md) |
| `async` on `Execute`                                              | [FOAM103](../diagnostics/foam103.md) |
| `await` in a lambda in `Execute`                                  | [FOAM201](../diagnostics/foam201.md) |
| A service as a parameter of the operation's `Execute`             | [FOAM103](../diagnostics/foam103.md) |
| Calling the executor (call the step directly)                     | [FOAM207](../diagnostics/foam207.md) |
| A helper on another type that returns a step                      | [FOAM212](../diagnostics/foam212.md) |
| `??` between steps (use `?:`)                                     | [FOAM201](../diagnostics/foam201.md) |
| `orderby`, `join` or `group` in a query                           | [FOAM219](../diagnostics/foam219.md) |
| A step as the result of `Map` (use `Then`)                        | [FOAM205](../diagnostics/foam205.md) |
| `Select` that creates steps (a warning)                           | [FOAM220](../diagnostics/foam220.md) |
| `list.ForEach(...)` that creates steps (use `ForEach(list, ...)`) | [FOAM221](../diagnostics/foam221.md) |

Foam cannot see the steps inside a helper method on another type. Use a [private `IStep<T>` method](../writing-steps.md#name-a-part-with-a-private-method) on the operation itself, or put shared work in a `[Step]` in the group. See [Best Practices](../best-practices.md) for guidance on deciding what to make a step.
