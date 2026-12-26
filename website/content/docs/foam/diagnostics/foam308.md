---
title: "FOAM308"
metaTitle: "FOAM308: Invalid OrElse result - Foam"
description: "Invalid OrElse result: what this Foam build error means and how to fix it."
---

**Invalid OrElse result.** This is a build error.

# The message

Foam puts names from your code in place of the words in braces.

`'{expression}' in '{context}' is not a valid OrElse result.`

`Return a step of type '{resultType}', Error(...), or the error itself.`

An inline `OrElse` handler can return a step with the same result type as its source, including `Ok(...)`. Return `Error(new Rejected())` to replace the error, not a bare `new Rejected()`. Return `error` or `Error(error)` to pass the received error through. A cast to `object` keeps the same instance, so `(object)error` passes it through too.

A pattern variable that names the error, such as `Denied d => d`, passes it through too, if the pattern's type is a reference type. The pattern can combine the variable with `and`, as in `Denied d and not null => d`. A `var` variable counts only as the whole pattern, as in `var received => received`. A value-type pattern variable is a copy, so return `error` instead. A variable that reads part of the error's data, such as `Denied { Reason: var reason }`, is not the error. A parameter or variable that the handler assigns is not the error either; in a fluent chain the message then adds `The handler assigns '{name}', so it may not be the received error.`

This rule applies inside `[Step]` and in fluent chains. A fluent chain also accepts the pattern variable of a `case` label of a `switch` statement and of an `is` test, such as `error is Denied d ? d : Ok(1)`. A `[Step]` composes only `switch` expressions on the error, so it reports those two forms as [FOAM201](./foam201.md) and [FOAM306](./foam306.md).
See also [FOAM307](./foam307.md) for the inverse mistake and [FOAM924](./foam924.md) for checks at run time.
