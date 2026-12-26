---
title: "FOAM102"
metaTitle: "FOAM102: Invalid Execute member - Foam"
description: "Invalid Execute member: what this Foam build error means and how to fix it."
---

**Invalid Execute member.** This is a build error.

# What you saw

```text wrap
'ReadTitle' needs one instance method named 'Execute'. Found 'static Foam.Result<string> Execute()'. Use one non-generic method with a body and by-value parameters: 'Foam.Result<string> Execute()'. See https://chillicream.com/docs/foam/diagnostics/foam102 or docs/diagnostics/foam102.md in the Foam package.
```

# Why it fires

A `[Step]` record must declare exactly one member named `Execute`. It must be an instance method with a body, no method type parameters, and only by-value parameters. Foam needs that one declaration to know what to call and what inputs and result to expect.

# How to fix it

## `Execute` is static

Remove `static` so Foam can call the method on the step instance.

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record ReadTitle
{
    private static Result<string> Execute() => Ok("Draft");
}
```

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record ReadTitle
{
    private Result<string> Execute() => Ok("Draft");
}
```

## `Execute` is missing

Rename the intended entry point to `Execute`, or add it if the record has no entry point yet.

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record ReadTitle(string Title)
{
    public Result<string> Read() => Ok(Title);
}
```

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record ReadTitle(string Title)
{
    private Result<string> Execute() => Ok(Title);
}
```

## `Execute` is only declared on a base record

An inherited `Execute` does not count. Move the shared logic to a protected helper on the base record. Declare a private `Execute` on the step that calls the helper.

```csharp
using Foam;
using static Foam.Flow;

public record TitleReader
{
    public virtual Result<string> Execute() => Ok("Draft");
}

[Step]
public sealed partial record ReadTitle : TitleReader;
```

```csharp
using Foam;
using static Foam.Flow;

public record TitleReader
{
    protected string ReadTitleCore() => "Draft";
}

[Step]
public sealed partial record ReadTitle : TitleReader
{
    private Result<string> Execute() => Ok(ReadTitleCore());
}
```

## `Execute` is not a method

Replace the property or other member named `Execute` with a method. If you still need that member, give it a different name.

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record ReadTitle(string Title)
{
    public Result<string> Execute => Ok(Title);
}
```

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record ReadTitle(string Title)
{
    private Result<string> Execute() => Ok(Title);
}
```

## More than one member is named `Execute`

Keep one entry point. Rename any overload you still need as a helper.

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record ReadTitle(string Title)
{
    private Result<string> Execute() => Ok(Title);
    private Result<string> Execute(bool trim) => Ok(trim ? Title.Trim() : Title);
}
```

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record ReadTitle(string Title)
{
    private Result<string> Execute() => Ok(Title);
    public Result<string> Read(bool trim) => Ok(trim ? Title.Trim() : Title);
}
```

## `Execute` is generic

Remove the method type parameters and replace any use of them in the signature. Here the leaf takes `CultureInfo` directly.

```csharp
using System.Globalization;
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record ReadTitle(string Title)
{
    private Result<string> Execute<TCulture>(TCulture culture)
        where TCulture : CultureInfo
        => Ok(Title.ToUpper(culture));
}
```

```csharp
using System.Globalization;
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record ReadTitle(string Title)
{
    private Result<string> Execute(CultureInfo culture) => Ok(Title.ToUpper(culture));
}
```

## `Execute` has a by-reference parameter

Pass parameters by value. Remove `in`, `ref`, `ref readonly`, or `out`. Return data from the step as its result rather than through an `out` or `ref` parameter.

```csharp
using System.Globalization;
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record ReadTitle(string Title)
{
    private Result<string> Execute(in CultureInfo culture) => Ok(Title.ToUpper(culture));
}
```

```csharp
using System.Globalization;
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record ReadTitle(string Title)
{
    private Result<string> Execute(CultureInfo culture) => Ok(Title.ToUpper(culture));
}
```

## The `Execute` declaration has no body

Put the body on the same method declaration. A `partial` record is fine, but do not split `Execute` into a partial method declaration and implementation.

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record ReadTitle(string Title)
{
    private partial Result<string> Execute();
}

public sealed partial record ReadTitle
{
    private partial Result<string> Execute() => Ok(Title);
}
```

```csharp
using Foam;
using static Foam.Flow;

[Step]
public sealed partial record ReadTitle(string Title)
{
    private Result<string> Execute() => Ok(Title);
}
```

# What not to do

Do not make an extra `Execute` overload private to hide it. Foam counts all members with that name, regardless of accessibility.

# Related

- [FOAM103: Invalid Execute result signature](./foam103.md): the method shape is accepted, but its return type or parameter list is not supported for a leaf or composition.
- [Your first Foam step](../first-step.md): declare a leaf and return a value.
