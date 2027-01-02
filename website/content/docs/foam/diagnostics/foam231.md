---
title: "FOAM231"
metaTitle: "FOAM231: Private method that cannot be part of a plan - Foam"
description: "How to fix the declaration or use of a private Foam composition method."
---

**Private method that cannot be part of a plan.** FOAM231 reports a private method that the operation cannot use as part of its plan.

# How to fix it

- **Called outside the plan or on another instance.** Call the method on the current instance in `Execute` or in another private `IStep<T>` method that the plan runs. Do not store it as a delegate or call it from `Map` to compute a value.
- **Recursive `IStep<T>` method.** Move the recursive work to a `[Step]` record. If the method calls its own operation, move that call to `Execute` instead.
- **Step parameter.** Pass only values to the method. To take a step as an input, declare a `[Step]` wrapper.
- **Wrapper child.** Move any use of the child into the wrapper's `Execute`. A private method can name the child in `nameof`, but cannot read or run it.
- **Reference parameter or return.** Pass inputs by value without `ref`, `in` or `out`, and return the step by value.
- **Partial method.** Write one declaration with a body and remove `partial`.
- **`params` parameter.** Take an array or a list and pass it as one argument.
- **Missing type arguments.** Write the type arguments at the call if C# cannot infer them.
- **Arguments that Foam cannot bind.** Correct the arguments. If an argument reads generated code that Foam cannot see while building the plan, read that value inside the private `Result<T>` method instead.
- **Overloaded or reserved name.** Give the method a name that no other member or generated member uses.
- **Type parameter name.** Use a name distinct from the operation name, its type parameters and Foam's reserved names, such as `Plan` or names that start with `__Foam`.

A private `Result<T>` method can recurse. Each time a recursive call chain reaches that method, it must use the same type arguments. Foam cannot check a call that C# binds through `dynamic`. If a chain of generic result methods exceeds the analysis limit, move part of the work into a `[Step]` record. Methods without type parameters do not count as generic calls. A cycle through one of those methods can still reach a generic method along several paths, and Foam limits how many distinct generic paths it checks.

# Related

- [Write steps](../writing-steps.md): choose between a private method and a `[Step]` record.
- [FOAM212: Helper returning a step](./foam212.md): a method used as a plan call must be private to the operation or a `[Step]` record.
- [FOAM405: Attribute for the other kind of step](./foam405.md): private composition methods do not declare conditions.
