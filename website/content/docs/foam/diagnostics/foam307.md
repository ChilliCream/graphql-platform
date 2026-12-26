---
title: "FOAM307"
metaTitle: "FOAM307: Step returned from MapError - Foam"
description: "Step returned from MapError: what this Foam build error means and how to fix it."
---

**Step returned from MapError.** This is a build error.

# The message

Foam puts names from your code in place of the words in braces.

`'{expression}' in '{step}' returns a step from MapError.`

`Return the new error, Error(...), or the error itself.`

An inline `MapError` selector maps errors, not steps. Return `new Gone(id)` or `Error(new Gone(id))` to replace the error. Return `error` or `Error(error)` to pass the received error through. Use `OrElse` to run a recovery step.

This rule applies inside `[Step]` and in fluent chains.
See also [FOAM308](./foam308.md) for the inverse mistake and [FOAM925](./foam925.md) for checks at run time.
