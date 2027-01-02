---
title: "FOAM222"
metaTitle: "FOAM222: Type cannot be named in generated code - Foam"
description: "Type cannot be named in generated code: what this Foam build error means and how to fix it."
---

**Type cannot be named in generated code.** This is a build error.

Foam needs to write a type from the author's step into a separate generated file. The diagnostic marks the declaration or expression that uses the type.

If the type occurs in the step’s declared value, inputs, errors, services, conditions, or constraints, Foam emits no declaration or group factory for the step. For a grouped step, calls such as `Items.Read()` can also fail to compile until the type is fixed. If only a value inside a composition is affected, Foam keeps its declaration and any group factory, but emits a throwing placeholder instead of an executable plan, just as for [FOAM201](./foam201.md).

# File-local type

```csharp
using Foam;

file record Row;

[Step]
internal partial record Read
{
    private Row Execute() => new();
}
```

```text wrap
Generated code cannot name the file-local type 'global::Row' used in 'Read'. Use a named type visible outside this file. See https://chillicream.com/docs/foam/diagnostics/foam222 or docs/diagnostics/foam222.md in the Foam package.
```

The C# compiler also reports an error on the authored signature:

```text wrap
CS9051: File-local type 'Row' cannot be used in a member signature in non-file-local type 'Read'.
```

Declare `Row` without `file` so Foam can name it from a separate file:

```csharp
using Foam;

internal record Row;

[Step]
internal partial record Read
{
    private Row Execute() => new();
}
```

A copied expression can also need a file-local type without returning one, for example `.Map(x => new Row(x).Value)` or `.Map(x => FileHelper.Increment(x))`. The diagnostic marks the reference inside the expression. Make the type or helper `internal`, or move the work into a leaf whose signature uses only types visible outside the file.

An alias does not make a file-local type visible to generated code, even when the type is nested inside a generic argument. For example, a composition that uses `new Rows()` with these declarations gets FOAM222 at `Rows`:

```csharp
using Rows = System.Collections.Generic.List<Row>;

file record Row(int Value);
```

Keep the alias and declare `Row` as `internal record Row(int Value);` to make the same expression usable. Foam omits copied `using` directives whose target contains a file-local type, even if the directive names that type through an alias in an enclosing scope. Compositions that do not use the file-local type can still compile.

Foam uses a reference's extern alias when a type is only available through that reference. The authored use can also come from a `global using` in another file; it does not require a second extern alias declaration. Rename a `using` alias if it has the same name as an extern alias of a referenced assembly.

# Anonymous type

```csharp
using Foam;

[Step]
public partial record A(int Value)
{
    private int Execute() => Value;
}

[Step]
public partial record Read
{
    private IStep<int> Execute() => (from x in new A(1) let row = new { Value = x } select row).Map(row => row.Value);
}
```

```text wrap
Generated code cannot name the anonymous type used in 'Read'. Use a named type or tuple for the computed value. See https://chillicream.com/docs/foam/diagnostics/foam222 or docs/diagnostics/foam222.md in the Foam package.
```

Use a tuple or a named type for the slot:

```csharp
using Foam;

[Step]
public partial record A(int Value)
{
    private int Execute() => Value;
}

[Step]
public partial record Read
{
    private IStep<int> Execute() => (from x in new A(1) let row = (Value: x, Offset: 0) select row).Map(row => row.Value);
}
```

A variable that a condition declares has the same limit when a branch reads it. `new { Value = 1 } is var row ? new A(row.Value) : new A(0)` gets FOAM222 at `row`. A variable that only the condition itself reads can have an anonymous type.

# Dynamic value

```csharp
using Foam;

[Step]
public partial record A(int Value)
{
    private int Execute() => Value;
}

[Step]
public partial record Read
{
    private IStep<int> Execute() => from x in new A(1) let d = (dynamic)x from y in new A((int)d) select y;
}
```

```text wrap
Generated code cannot use 'dynamic' for the value in 'Read'. Use a static type for the value. See https://chillicream.com/docs/foam/diagnostics/foam222 or docs/diagnostics/foam222.md in the Foam package.
```

Keep the static `int` type in the slot:

```csharp
using Foam;

[Step]
public partial record A(int Value)
{
    private int Execute() => Value;
}

[Step]
public partial record Read
{
    private IStep<int> Execute() => from x in new A(1) let d = x from y in new A(d) select y;
}
```

# Inaccessible type

A step's result type and every error type it can return must be at least as visible as the step. A public step needs public types; an internal step can also use internal types. A type's effective visibility includes its containing types, generic type arguments, and array element types.

```csharp
using Foam;

[Step]
public partial record Read
{
    private sealed record Row;

    private Row Execute() => new();
}
```

```text wrap
Generated code cannot expose the inaccessible type 'global::Read.Row' used in 'Read'. Make the type accessible to generated code: use a public type for a public step, or an internal type for an internal step. See https://chillicream.com/docs/foam/diagnostics/foam222 or docs/diagnostics/foam222.md in the Foam package.
```

Make the type public so the public generated step can expose it:

```csharp
using Foam;

[Step]
public partial record Read
{
    public sealed record Row;

    private Row Execute() => new();
}
```

## Private Mocha message

The generated Mocha registration must be able to name the message from elsewhere in the assembly. If the step or any containing type is not visible there, Foam keeps the step and its plan but generates no registration for it.

A private message in a step group reports FOAM222 on `ReadDraftId`:

```csharp
using Foam;
using Mocha.Mediator;

public static partial class Projects
{
    [Step]
    private sealed partial record ReadDraftId(int Id) : IQuery<int>
    {
        private int Execute() => Id;
    }
}
```

```text wrap
The message 'ReadDraftId' is not visible to the generated Mocha registration. Declare it as 'internal' or 'public' in a partial class that is not a step, or remove the message interface and call it as a private step. See https://chillicream.com/docs/foam/diagnostics/foam222 or docs/diagnostics/foam222.md in the Foam package.
```

Make `ReadDraftId` `internal` or `public` to register it, and make sure all its containing types are visible to the assembly too.

A private step inside an operation reports the same error on `FindDraft`:

```csharp
using Foam;
using Mocha.Mediator;

[Step]
public sealed partial record ReadDraft(int Id)
{
    private IStep<int> Execute() => new FindDraft(Id);

    [Step]
    private sealed partial record FindDraft(int Id) : IQuery<int>
    {
        private int Execute() => Id;
    }
}
```

```text wrap
The message 'FindDraft' is not visible to the generated Mocha registration. Declare it as 'internal' or 'public' in a partial class that is not a step, or remove the message interface and call it as a private step. See https://chillicream.com/docs/foam/diagnostics/foam222 or docs/diagnostics/foam222.md in the Foam package.
```

A step inside an operation must stay `private` ([FOAM101](./foam101.md)). Move `FindDraft` out of `ReadDraft` to register it, or remove `IQuery<int>` and keep calling it with `new` inside `ReadDraft`.

## Private condition in a step group

A condition can be a private type in a partial class that contains the steps that prove or require it. Other code can call those steps but cannot name the condition. Foam still checks that the proof runs before the guarded step, even though the factory signature does not mention the condition.

```csharp
using Foam;
using static Foam.Flow;

public sealed record Client(int Id);
public sealed record Denied;

public static partial class Clients
{
    private sealed class MayDelete;

    [Step]
    public sealed partial record Check([Proves<MayDelete>] Client Client)
    {
        private Result<Unit> Execute() => Client.Id > 0 ? Ok() : Error(new Denied());
    }

    [Step]
    public sealed partial record Delete([Requires<MayDelete>] Client Client)
    {
        private void Execute() { }
    }
}

[Step]
public sealed partial record DeleteClient(Client Client)
{
    private IStep<Unit> Execute() => Clients.Check(Client).Then(_ => Clients.Delete(Client));
}
```

A composition that cannot name the private condition does not guarantee it on a returned value. If a later step needs the condition, run the check again or return the value from a composition in the group.

## Error less visible than its step

`Load` reports FOAM222 at `Error(new Missing())` because callers cannot name its private error. Making `Missing` public fixes the public step. To keep the error internal, make both `Load` and `Missing` internal:

```csharp
using Foam;
using static Foam.Flow;

[Step]
internal partial record Load
{
    internal sealed record Missing;

    private Result<int> Execute() => Error(new Missing());
}
```

If a public composition calls this internal `Load` and lets `Missing` escape, FOAM222 marks the call to `new Load()`. The composition gets no error union or typed error contract. It can remain public if it handles the error with `OrElse` or replaces it with a public error using `MapError`.

## Internal error from another assembly

If the imported step uses an `internal` error type, the consuming assembly cannot name it unless the defining assembly grants access. Make the error type `public`, or add `[assembly: InternalsVisibleTo("ConsumerAssembly")]` in the defining assembly, using the consuming assembly's name.
