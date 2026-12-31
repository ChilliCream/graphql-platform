---
title: "FOAM309"
metaTitle: "FOAM309: Error handler on a step without errors - Foam"
description: "Error handler on a step without errors: what this Foam build warning means and how to fix it."
---

**Error handler on a step without errors.** This is a build warning. Your build still succeeds.

# The message

Foam puts names from your code in place of the words in braces.

`'{handler}' handles the errors of a step that has none.`

`'{source}' cannot fail.`

`Remove the '{handler}' call.`

Foam warns when `OrElse` or `MapError` handles a source that cannot produce a failure. This includes a step passed directly to `OrElse`, such as `Ok(1).OrElse(Ok(2))`. The build still succeeds. For example, `Ok(1)` always succeeds, so this callback never runs:

```csharp
using Foam;
using static Foam.Flow;

[Step] public partial record Read
{
    private IStep<int> Execute()
        => Ok(1)
            .OrElse(error =>
                error switch
                {
                    _ => Ok(2)
                }
            );
}
```

Remove the handler and keep the source:

```csharp
using Foam;
using static Foam.Flow;

[Step] public partial record Read
{
    private IStep<int> Execute() => Ok(1);
}
```

# A wrapper without errors to handle

`'{call}' handles errors that its child does not have.`

`The child cannot fail with '{errors}'.` or `The child cannot fail.`

`Remove the wrapper if it does nothing else.`

A [wrapper](../wrapping-steps.md#handle-the-errors-of-the-child) can handle errors of its child. Foam warns at a call whose child cannot fail with any of them. Here, `GetTitle` never fails, so `Operators.OrNull` never returns `null`:

```csharp
using Foam;
using static Foam.Flow;

public static partial class Operators
{
    [Step]
    public sealed partial record OrNull<T>(IStep<T> Next) where T : class
    {
        private IStep<T?> Execute() => Next.Map(value => (T?)value).OrElse(_ => Ok<T?>(null));
    }
}

[Step]
public sealed partial record GetTitle
{
    private string Execute() => "Untitled";
}

[Step]
public sealed partial record FindTitle
{
    private IStep<string?> Execute() => Operators.OrNull(new GetTitle());
}
```

`Operators.OrNull` does nothing else, so call the child directly:

```csharp
using Foam;

[Step]
public sealed partial record GetTitle
{
    private string Execute() => "Untitled";
}

[Step]
public sealed partial record FindTitle
{
    private IStep<string> Execute() => new GetTitle();
}
```
