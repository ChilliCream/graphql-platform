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
