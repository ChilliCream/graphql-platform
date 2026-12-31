---
title: "FOAM310"
metaTitle: "FOAM310: Incomplete error switch - Foam"
description: "Incomplete error switch: what this Foam build error means and how to fix it."
---

**Incomplete error switch.** This is a build error.

# The message

Foam puts names from your code in place of the words in braces.

`The switch in '{MapError|OrElse}' has no arm for unknown errors.`

`The switch in '{MapError|OrElse}' has no arm for '{error}'. '{source}' can fail with '{error}'.`

`Add a last arm: '_ => error'.`

A switch on the error in an inline handler must have an arm for each declared error or a catch-all arm. If Foam cannot list the source errors, the switch needs a catch-all. This can happen when the source is a handwritten step, publishes an open error contract, or a fluent combinator exposes only `IStep<T>`. The rule applies inside `[Step]` and in fluent chains.

An arm has to cover the declared error class itself. An arm for a subclass, or for an interface that the class does not implement, is not enough unless the class is abstract.

A switch on a handler parameter that the handler assigns gets no FOAM310. In a fluent chain outside a `[Step]`, only the compiler's CS8509 warning remains. Inside a `[Step]`, Foam rejects the handler itself: a block body is [FOAM201](./foam201.md), and an expression body that writes to the parameter is [FOAM306](./foam306.md).

Inside a wrapper, the errors of the child are not known. A switch on them without a catch-all arm is reported as [FOAM507](./foam507.md) instead of FOAM310. Add the arm `_ => error`, or handle every error.

# MapError

Incomplete:

```csharp
new HandwrittenLoad().MapError(error => error switch
{
    NotFound => new Gone()
});
```

Handle all remaining errors by passing them through:

```csharp
new HandwrittenLoad().MapError(error => error switch
{
    NotFound => new Gone(),
    _ => error
});
```

# OrElse

Incomplete:

```csharp
new HandwrittenLoad().OrElse(error => error switch
{
    NotFound => Create()
});
```

Recover from `NotFound` and leave other errors unchanged:

```csharp
new HandwrittenLoad().OrElse(error => error switch
{
    NotFound => Create(),
    _ => error
});
```

Leave the last arm unguarded. A guard that can fail still leaves some errors unhandled. A handler that does not switch on the error does not need a catch-all arm. Passing unknown failures through does not close the error set; a Mocha message must handle them before its response boundary ([FOAM601](./foam601.md)).
