---
title: "FOAM311"
metaTitle: "FOAM311: Value type is also an error type - Foam"
description: "Value type is also an error type: what this Foam build error means and how to fix it."
---

**Value type is also an error type.** This is a build error.

# What you saw

```text wrap
'Normalize' uses 'System.String' as its value and as an error. A caller cannot tell a value from an error of the same type. Give the error its own type, for example a record. See https://chillicream.com/docs/foam/diagnostics/foam311 or docs/diagnostics/foam311.md in the Foam package.
```

# Why it fires

A flat typed result uses the value type and each error type as separate cases. If the same type is used for both, a caller cannot tell which case it matched. The error can come from `Execute` or from a step that it composes; an open error contract also counts `Foam.Failure` as an error type.

Foam does not report a value type that is an interface or base type of an error, so write the error arms first: C# counts a value-type arm as covering the errors too, so a `switch` without error arms before it builds without a warning and throws `SwitchExpressionException` on such a failure.

# How to fix it

## A step returns a string on success and on failure

```csharp
using Foam;
using static Foam.Flow;

[Step]
public partial record Normalize(string Input)
{
    private Result<string> Execute() => Input.Length > 0 ? Ok(Input.Trim()) : Error("empty");
}
```

Give the error a distinct type:

```csharp
using Foam;
using static Foam.Flow;

public record Empty;

[Step]
public partial record Normalize(string Input)
{
    private Result<string> Execute() => Input.Length > 0 ? Ok(Input.Trim()) : Error(new Empty());
}
```

# What not to do

Do not make the value nullable to distinguish it from the error. Foam ignores nullable annotations for this check and treats nullable value types such as `int?` as their underlying type.

# Related

- [FOAM302: Unknown error type](./foam302.md)
- [Handle failures with OrElse and MapError](../errors/handling-errors.md#orelse)
