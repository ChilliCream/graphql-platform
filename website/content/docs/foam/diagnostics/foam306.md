---
title: "FOAM306"
metaTitle: "FOAM306: Error value used outside a switch - Foam"
description: "Error value used outside a switch: what this Foam build error means and how to fix it."
---

**Error value used outside a switch.** This is a build error.

# The message

Foam puts names from your code in place of the words in braces.

`'{expression}' in '{step}' uses the error '{name}' directly.`

`Switch on '{name}' or return it unchanged. To read an error's data, match its type.`

Inside a `[Step]` composition, switch on the whole `error` or return it unchanged. Reading it directly in a `when` guard, logging it in an arm or passing it to a method also reports FOAM306. Match the specific type and use the pattern variable instead:

| Where you need the data | Avoid                                                 | Use                                            |
| ----------------------- | ----------------------------------------------------- | ---------------------------------------------- |
| In a guard              | `NotFound missing when error is NotFound { Id: > 0 }` | `NotFound missing when missing.Id > 0`         |
| In a logging arm        | `NotFound => LogAndTranslate(error)`                  | `NotFound missing => LogAndTranslate(missing)` |
| In a method argument    | `NotFound => CreateFrom(error)`                       | `NotFound missing => CreateFrom(missing)`      |

Both helpers take an `object`: `LogAndTranslate` returns a replacement error for `MapError`, and `CreateFrom` creates a fallback step for `OrElse`. Keep `_ => error` to pass other failures through. See [Handle failures with OrElse and MapError](../errors/handling-errors.md#orelse).
