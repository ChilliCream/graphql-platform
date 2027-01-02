---
title: "FOAM201"
metaTitle: "FOAM201: Unrecognized plan construct - Foam"
description: "Unrecognized plan construct: what this Foam build error means and how to fix it."
---

**Unrecognized plan construct.** This is a build error.

# What you saw

```text wrap
'Projects.ProjectTitle' cannot compose '(Title is null ? null : Titles.ReadTitle(Title)) ?? Titles.ReadTitle(DefaultTitle)'. 'CoalesceExpression' has no plan node for this use. Move the work into a leaf returning a value or a 'Result<T>'. Compose that leaf at this site. Do not cast the expression to 'IStep<T>' to hide its shape. See https://chillicream.com/docs/foam/diagnostics/foam201 or docs/diagnostics/foam201.md in the Foam package.
```

# Why it fires

Foam must turn the expression in a composition's `Execute` or a private `IStep<T>` method into a static plan. Valid C# can still use an expression that Foam cannot represent as a plan node. Without that node or a plan for the called composition, Foam cannot verify the calls and their contracts.

# How to fix it

## Two assemblies define the same condition type name

Foam cannot use a condition or scope when another assembly defines a different type with the same full name.

```text wrap
Type 'Shared.Writable' is defined in both 'Orders' and 'Projects'. Give the types different names. See https://chillicream.com/docs/foam/diagnostics/foam201 or docs/diagnostics/foam201.md in the Foam package.
```

Use one shared type if the two steps mean the same condition. If the conditions differ, rename one type and update the steps that use it. Here the order steps use `OrderWritable`:

```csharp
using Foam;

namespace Shared;

public sealed class OrderWritable;

public static partial class OrderSteps
{
    [Step]
    public sealed partial record Read(int Id)
    {
        [return: Proves<OrderWritable>]
        private int Execute() => Id;
    }

    [Step]
    public sealed partial record Save([Requires<OrderWritable>] int Id)
    {
        private int Execute() => Id;
    }
}

[Step]
public sealed partial record SaveOrder(int Id)
{
    private IStep<int> Execute() => new OrderSteps.Read(Id).Then(id => new OrderSteps.Save(id));
}
```

## The expression has no plan node

This composition uses `??` to select a step. Foam cannot represent null coalescing between steps in the plan. Use a conditional expression to choose which step runs, including when a private method is the fallback. Call a private plan method directly rather than using `?.`, and test its returned value after it runs.

```csharp
using Foam;
using static Foam.Flow;

namespace Projects;

public static partial class Titles
{
    [Step]
    public sealed partial record ReadTitle(string Title)
    {
        private Result<string> Execute() => Ok(Title.Trim());
    }
}

[Step]
public sealed partial record ProjectTitle(string? Title, string DefaultTitle)
{
    private IStep<string> Execute() => (Title is null ? null : Titles.ReadTitle(Title)) ?? Titles.ReadTitle(DefaultTitle);
}
```

Choose the title inside the leaf and call that leaf directly. The default still applies only when `Title` is null. The leaf can return a plain value when it does not report a Foam failure.

```csharp
using Foam;
using static Foam.Flow;

namespace Projects;

public static partial class Titles
{
    [Step]
    public sealed partial record ReadTitle(string? Title, string DefaultTitle)
    {
        private Result<string> Execute() => Ok((Title ?? DefaultTitle).Trim());
    }
}

[Step]
public sealed partial record ProjectTitle(string? Title, string DefaultTitle)
{
    private IStep<string> Execute() => Titles.ReadTitle(Title, DefaultTitle);
}
```

## Foam cannot resolve a computed value's type

When Foam cannot resolve the type of an intermediate value, it can report `Generated code cannot name the type of the computed value. Use a named type or tuple for the computed value.` For known types that cannot be used in generated code, including anonymous types, see [FOAM222](./foam222.md).

## Foam cannot infer the type argument of `Flow.Ok`

Some values have no type of their own in C#, such as a collection expression, `null` or `default`. `Flow.Ok` then needs its type argument. For example, `Operators.Echo(Flow.Ok([y, 1]))` reports:

```text wrap
'Composition' cannot compose 'Flow.Ok([y, 1])'. The generator cannot infer the value type of 'Flow.Ok'. Specify the type argument on 'Flow.Ok', for example 'Flow.Ok<int>(y + 1)'. For this call, replace 'T' in 'Flow.Ok<T>([y, 1])' with the value type. See https://chillicream.com/docs/foam/diagnostics/foam201 or docs/diagnostics/foam201.md in the Foam package.
```

Put the type argument on `Flow.Ok`, not on the enclosing step factory: `Operators.Echo(Flow.Ok<int[]>([y, 1]))`.

## A callback passes a private result method as a method group

In `ForEach` and `ParallelForEach`, pass a lambda that calls the method, such as `item => Check(item)`. To use a private result method after another step, call it in a `Then` lambda and use `Map` on the resulting value. `Map` on its own would pass the whole `Result<T>` along as data.

## A loop runs over `dynamic` items

`ForEach` and `ParallelForEach` need items of a static type. Here each quantity is `dynamic`:

```csharp
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Foam;
using static Foam.Flow;

namespace Orders;

public static partial class Stock
{
    [Step]
    public sealed partial record Reserve(int Quantity)
    {
        private int Execute() => Quantity;
    }
}

[Step]
public sealed partial record ReserveAll(List<dynamic> Quantities)
{
    private IStep<ImmutableArray<int>> Execute() => ForEach(Quantities, quantity => Stock.Reserve((int)quantity));
}
```

```text wrap
'Orders.ReserveAll' cannot compose 'Quantities'. 'ForEach' does not support 'dynamic' items. Convert the items to a static type before the loop, for example with 'items.Select(item => (Line)item)', and do not declare the item as 'dynamic'. See https://chillicream.com/docs/foam/diagnostics/foam201 or docs/diagnostics/foam201.md in the Foam package.
```

Convert the items in the collection that you pass to the loop. A type on the lambda parameter alone, such as `(int quantity) => ...`, is a C# error, because C# does not convert a `List<dynamic>` to a collection of `int`.

```csharp
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Foam;
using static Foam.Flow;

namespace Orders;

public static partial class Stock
{
    [Step]
    public sealed partial record Reserve(int Quantity)
    {
        private int Execute() => Quantity;
    }
}

[Step]
public sealed partial record ReserveAll(List<dynamic> Quantities)
{
    private IStep<ImmutableArray<int>> Execute()
        => ForEach(Quantities.Select(quantity => (int)quantity), quantity => Stock.Reserve(quantity));
}
```

You see the same error when the items have a static type, but the lambda declares its parameter as `dynamic`. Remove that type. Items that only contain a `dynamic` value, such as the entries of a `Dictionary<string, dynamic>`, need no conversion.

## An extension method hides the type of an error or a resource

The value of a step has no C# type until its factory is generated. If an extension method has the same name as a method of that value, C# picks the extension until then. Foam corrects the type in most places. It cannot do so for the argument of `Error`, the result of a `MapError` handler and the resource of `Provide`, because the plan needs these types first. Here the type of `b` has a method `Fault` that returns `Missing`, and an extension method `Fault` returns another type:

```text wrap
'Probe.Caller' cannot compose 'b.Fault()'. An extension method hides the type of this expression until the step factories exist. Cast the value to its type: '(Missing)(b.Fault())'. See https://chillicream.com/docs/foam/diagnostics/foam201 or docs/diagnostics/foam201.md in the Foam package.
```

Write the cast from the message. It states the type that the call has anyway.

A generic step call such as `Keep(b.Total())` has the same problem when the guessed type changes its inferred type arguments. Foam then reports [FOAM206](./foam206.md#an-extension-method-hides-the-type-of-an-argument). Write the type argument, for example `Keep<int>(b.Total())`.

## The generator cannot bind a block-bodied `Map`

`The generator cannot bind the Map block. Check the block's references and types before composing it.`

Fix any C# errors in the block. If it creates a step, compose that step instead of using it as data in the projection.

## A copied expression writes or hides a composition value

`Map`, `let` and `select` read earlier values by value. Foam rejects a copied expression that can write one of them. These uses count as writes, also through parentheses or `!`:

- an assignment, an increment or decrement, or passing the value by `ref` or `out`, also for a field, property or indexer of a struct and also inside an array initializer
- a call of a struct method that is not `readonly`, except `Equals`, `GetHashCode`, `ToString` and `CompareTo`
- an extension method, property or indexer with a `ref` receiver
- a method that C# calls for you on a struct when it is not `readonly`, or when it is an extension with a `ref` receiver:
  - `Deconstruct` for a positional pattern such as `value is (1, _)` or `value is var (a, b)`. C# does not call it when every part is a discard, such as `value is (_, _)`, so that pattern is not a write. A nested pattern of discards counts as a discard only when its part cannot be null
  - `TryGetValue` of a `[Union]` struct for a pattern or `case` label that asks for a type or a constant, such as `value is int` or `value is > 5`, and for a pattern with positions behind one for an object, such as `value is object and (7, 1)`. The same patterns on the `Value` of the union count too, such as `value is { Value: int }`
  - `Cast` for a range variable with a type, such as `from int id in value` or `join int id in value`
  - `Slice` for a range, or for a list pattern that uses the slice
  - `GetAwaiter` for `await` and `GetPinnableReference` for `fixed`
- a `Length` or `Count` extension property with a `ref` receiver, when C# needs the length for an index from the end or for a range such as `value[^1]` or `value[1..]`
- an inline array taken as a `Span<T>`, for example by an argument, a range or `foreach (ref var item in value)`
- a write through a reference to the value that a call returns or a span holds, such as `Unsafe.AsRef(in value).Count = 1` or `MemoryMarshal.GetReference(span) = 1` for a `ReadOnlySpan<T>` of an inline array. Foam follows the reference through what a call, a member or a local function returns, into the parameters of a local function, through an `out` or `ref` argument that is a span, and through local variables: `ref` and `ref readonly` variables, spans, other ref structs, pointers, the parts of a deconstruction and the variable of a `foreach`. When a method of a ref struct takes the value and is not `readonly`, Foam also follows what that ref struct returns as readonly, such as `holder.Items` when the code calls `holder.Set(value)`. The code can also reach the ref struct through a `ref` variable, a `ref` conditional or a parameter of a local function. The limits are [below](#writes-that-foam-does-not-detect)
- a C# form that Foam does not know, such as `unsafe(value)` or `__makeref(value)`

C# usually matches the elements of a tuple literal in place, so the patterns above also count on an element of a literal that names the value, with a nested pattern or with a dotted name: `(value, 1) is { Item1: { Value: int } }` and `(value, 1) is { Item1.Value: int }` are the same write.

The rule also holds for a part of the value: a field, an element of an inline array, or a property or indexer that returns a `ref`. A `readonly` field is copied before a method runs on it, and a `ref` from a `readonly` property or indexer points outside the value, so a method call on either does not count.

Foam reads the declaration of a method, not its body. Only a local function in the copied code is read as a whole. A method that is not `readonly` therefore counts as a write even when it changes nothing. Mark it, or the whole struct, `readonly` to use it. When Foam cannot tell which overload or extension a call means, the call counts as a write if one of the candidates can write. The same holds for an argument that is an inline array while the called method is not known yet, because the method could take a `Span<T>`.

A method that takes the value by `in`, by `ref readonly` or as a `ReadOnlySpan<T>` can return a reference to it. When it returns a `ref`, a pointer, a `Span<T>` or another ref struct that can write, a write to the result counts as a write of the value, even when the method returns a reference to something else. For a store such as `store[in value] = 1`, pass a copy of the value in a local variable instead. The same rule covers passing that span or pointer to a method, or calling a method of the span that is not known to only read. Reading the result is fine, as in `Unsafe.AsRef(in value).Count`, and so is a write that reaches an object, such as an element of an array or a `List<T>`.

A `ref` argument always counts as a write, even when the method only reads it. Use `in` to read, as in `Vector64.LoadUnsafe(in MemoryMarshal.GetReference(span))`.

A member of the struct wins over an extension with a `ref` receiver only when C# can use it for the call. C# passes over a `Cast` whose constraints the type does not meet, over a `Deconstruct` whose parameters are not `out`, and over a `Length` or `Count` that is not an `int` instance property with a getter that the code can access, or that returns a `ref`. The extension then runs on the value, so this is a write.

Foam rejects these uses as well, although they do not write the value:

- a positional pattern that names the type of a part, such as `value is (int _, _)`, when every value of the part has that type
- a nested pattern of discards, such as `value is ((_, _), _)`, over a value from a generated factory
- a range variable with a type over a value from a generated factory, when the struct has a `Cast` with a constraint and an extension `Cast` with a `ref` receiver is in scope, even if the type meets the constraint
- a pattern such as `value is object o and (7, _)` on a `[Union]` struct that can write in the `TryGetValue` for `object` or `ITuple`, although C# matches the positions of `o`
- a pattern such as `value is { Value: (7, _) }` on such a union, although C# sometimes matches the positions of the object in `Value`, for example when an earlier `case` has already read it
- one of the patterns above on an element of a tuple literal, nested or with a dotted name, where C# matches a copy of the literal: when the literal has more than seven elements, when any arm or `case` of the `switch` has a `when` that is not a constant, and when an arm of a `switch` expression takes the whole tuple, such as `var pair => pair.Item2`
- an index from the end or a range over a value from a generated factory, when C# passes over the `Length` or `Count` of the struct and any extension property of that name with a `ref` receiver is in scope, even if C# takes another extension that does not write
- a write through a readonly result of a ref struct, such as `MemoryMarshal.GetReference(builder.Written) = 'x'`, when one of its methods takes the value in the same code, even if the write comes before that call or the result refers to the buffer of the ref struct
- code that passes on such a readonly result in a form that can write it: a pointer to it as an argument, a method call on another ref struct that holds it and also has a `Span<T>`, or a lambda that returns it
- a pointer to the value that the code casts to a number, such as `(nint)pointer`, even if it only checks the alignment
- a builder with a `Span<T>` whose method takes the value and returns the builder, when the code goes on with the result, such as `builder.Add(value).Add(other)` or `builder = builder.Add(value)`. When the method returns the builder by `ref`, `builder.Add(value)` alone is rejected too. A method whose result writes the value can have the same declaration. When the method changes the builder and returns it by value, call it in separate statements: `builder.Add(value); builder.Add(other);`. In every other case, pass a copy: `var copy = value; builder.Add(copy).Add(other);`

C# runs a member on a copy after a cast, in the statement `var (a, b) = value`, in a pattern on a part of the value and through a method group, so these are not writes. The `Value` of a `[Union]` struct is the exception: C# matches it with the `TryGetValue` of the union itself. On their own, the patterns `null`, `{ }` and `object` do not call `TryGetValue`, also on `Value`, so they are not writes either. C# does not add a `TryGetValue` to a union that you declare with the `union` keyword, so a pattern on such a union only reads it.

### Writes that Foam does not detect

The build accepts these writes, and the copy then gives another result than the authored code:

- a property getter or indexer getter of a struct that changes the struct, and such a change in the `GetEnumerator` that `foreach` or a spread calls, in the `GetAsyncEnumerator` that `await foreach` calls, or in `Equals`, `GetHashCode`, `ToString` or `CompareTo`. Mark these members `readonly` and the C# compiler reports such a change
- an indexer of a ref struct that takes the value as its argument and keeps it, such as `_ = holder[value]` and then `MemoryMarshal.GetReference(holder.Items) = 1`. Foam assumes that a getter only reads
- a method or a lambda that takes the value by `in`, by `ref readonly` or as a `ReadOnlySpan<T>` and writes it in its own body with code such as `Unsafe.AsRef`, also when it is called through an interface or a delegate. The declaration promises that the code only reads, and .NET does not define what happens when it writes. Foam finds such a write only in a local function of the copied code
- a ref struct or class that takes the value in one call and writes it in the body of a later one, such as `holder.Set(value)` and then `holder.Clear()`, or that makes a pointer, a `ref` or a `Span<T>` of it. Foam takes what a ref struct can write for storage of its own
- a write through a ref struct that got the value through a delegate or through a `ref` that a method returned, such as `Pick(ref holder).Set(value)` and then `MemoryMarshal.GetReference(holder.Items) = 1`
- a write through an interpolated string handler that keeps the value, when the handler takes it by `in`, or when the text is an argument of a method on a value from a generated factory. Foam finds the write when the handler takes a `ReadOnlySpan<T>` and its type is known, such as `Handler text = $"{span}"`

Copy the value to a local variable before code of any kind but the first. The authored code then changes the local copy as well.

### What Foam reports

A write to an outer slot would not reach later steps, so Foam rejects it:

```text wrap
'Composition' cannot compose 'o++'. The projection writes 'o', a value from the composition. Copy the value to a local variable before changing it. See https://chillicream.com/docs/foam/diagnostics/foam201 or docs/diagnostics/foam201.md in the Foam package.
```

A copied projection also cannot both read an outer value and declare a local with the same name if that local would conflict with a generated helper parameter:

```text wrap
'Composition' cannot compose the projection. The projection reads the outer variable 'o' and declares a local variable 'o'. Rename the local variable 'o'. See https://chillicream.com/docs/foam/diagnostics/foam201 or docs/diagnostics/foam201.md in the Foam package.
```

The same holds for a step argument, a condition or a `switch`, for example when an arm declares a variable with the name of an outer one that the matched value reads:

```text wrap
'Composition' cannot compose the expression. The expression reads the outer variable 'o' and declares a local variable 'o'. Rename the local variable 'o'. See https://chillicream.com/docs/foam/diagnostics/foam201 or docs/diagnostics/foam201.md in the Foam package.
```

The same write rule applies to step arguments, conditions, handler bodies, resource expressions, and cleanup callbacks. In this example, `A(o++)` passes the old value to `A` and changes `o`. The generated plan cannot carry that change to the next step.

```csharp
using Foam;

[Step]
public sealed partial record A(int Value)
{
    private int Execute() => Value;
}

[Step]
public sealed partial record Composition
{
    private IStep<int> Execute() => new A(3).Then(o => new A(o++).Then(y => new A(y * 1000 + o)));
}
```

```text wrap
'Composition' cannot compose 'o++'. The expression writes 'o', a value from the composition. Compute the new value with let or Map, or change it inside a leaf. See https://chillicream.com/docs/foam/diagnostics/foam201 or docs/diagnostics/foam201.md in the Foam package.
```

Keep `A` as written above. Replace the composition with one that computes the next value separately, without changing `o`. It returns `3004`.

```csharp
using Foam;

[Step]
public sealed partial record Composition
{
    private IStep<int> Execute()
        => new A(3)
            .Map(o => (Previous: o, Next: o + 1))
            .Then(values => new A(values.Previous).Then(y => new A(y * 1000 + values.Next)));
}
```

A variable that an expression reads only through `nameof` is not carried into the copy. A variable that a condition declares still has its name in the branches. Foam rejects a `nameof` of any other variable that is declared outside the copy, as the next section shows, unless a member or a type also has that name. Write the name as a string there.

## A copied expression reads a variable that is declared outside it

Foam copies an expression into generated code, such as a lambda body, a condition, or an argument of a step. A copy receives each variable that it reads from the plan, matched by where the variable is declared and never by name. A name that no variable of the plan matches would mean a member of the step with that name, or another variable, so Foam rejects the read instead:

```text wrap
'Orders.Report' cannot compose the expression that reads 'length'. 'length' is declared outside that expression, and generated code cannot carry its value there. Declare 'length' in the expression that reads it, or pass the value on with 'let', 'Then' or a pattern of the condition. See https://chillicream.com/docs/foam/diagnostics/foam201 or docs/diagnostics/foam201.md in the Foam package.
```

Here the third argument reads `length`, which an `out` argument of the same call declares. No step of the plan holds that value:

```csharp
using Foam;

namespace Orders;

[Step]
public sealed partial record ReadNumber(int Value)
{
    private int Execute() => Value;
}

public static partial class Operators
{
    [Step]
    public sealed partial record Label(int Left, IStep<int> Child, int Right)
    {
        private IStep<int> Execute() => Child;
    }
}

[Step]
public sealed partial record Report(string Text)
{
    private IStep<int> Execute() => Operators.Label(Measure(Text, out var length), new ReadNumber(1), length);

    private static int Measure(string text, out int length)
    {
        length = text.Length;
        return length;
    }
}
```

Pass the value on with `Then`, so that the later read takes the value of a lambda parameter:

```csharp
using Foam;
using static Foam.Flow;

namespace Orders;

[Step]
public sealed partial record ReadNumber(int Value)
{
    private int Execute() => Value;
}

public static partial class Operators
{
    [Step]
    public sealed partial record Label(int Left, IStep<int> Child, int Right)
    {
        private IStep<int> Execute() => Child;
    }
}

[Step]
public sealed partial record Report(string Text)
{
    private IStep<int> Execute() => Ok(Text.Length).Then(length => Operators.Label(length, new ReadNumber(1), length));
}
```

A read that the program never runs, such as the branch of a constant condition or code after a `return`, does not need the value of the variable. Foam still rejects it if the name means nothing in the copy. If the method contains a `goto`, Foam does not decide which statements are unreachable and treats such a read as one that runs.

A variable that a condition declares reaches the branches and the rest of the composition, where each copy reads its own value of it. Foam therefore rejects these writes to it, as in the section above:

- A write in a branch, in a `switch` arm, or anywhere after the conditional.
- A write in a lambda, a local function or a query inside the condition or the `when` clause, if the variable is read outside of it. That code can run after the copies took the value.

Any other write in the condition itself is accepted, because it happens before a branch takes the value.

## A branch reads a span from the condition

A condition can match a span and keep a part of it in a variable. When a branch reads that variable, Foam has to store its value in the plan until the branch runs. C# does not allow that for a ref struct, such as `ReadOnlySpan<char>` or `Span<int>`. Here the first branch reads `code`, a part of the span `Key.AsSpan()`:

```csharp
using System;
using Foam;

namespace App;

public static partial class Projects
{
    [Step]
    public sealed partial record FindProject(string Code)
    {
        private string Execute() => "Project " + Code;
    }
}

public static partial class Tasks
{
    [Step]
    public sealed partial record FindTask(string Key)
    {
        private string Execute() => "Task " + Key;
    }
}

[Step]
public sealed partial record Find(string Key)
{
    private IStep<string> Execute()
        => Key.AsSpan() is ['P', '-', .. var code] ? Projects.FindProject(code.ToString()) : Tasks.FindTask(Key);
}
```

```text wrap
'App.Find' cannot compose the branch that reads 'code'. 'code' has the type 'ReadOnlySpan<char>', and a branch cannot take a ref struct. Match the value that it comes from, for example the string or the array, or compute what the branch needs with 'Map' first. See https://chillicream.com/docs/foam/diagnostics/foam201 or docs/diagnostics/foam201.md in the Foam package.
```

Match the string itself. The same pattern works, and `code` is then a `string`:

```csharp
using Foam;

namespace App;

public static partial class Projects
{
    [Step]
    public sealed partial record FindProject(string Code)
    {
        private string Execute() => "Project " + Code;
    }
}

public static partial class Tasks
{
    [Step]
    public sealed partial record FindTask(string Key)
    {
        private string Execute() => "Task " + Key;
    }
}

[Step]
public sealed partial record Find(string Key)
{
    private IStep<string> Execute()
        => Key is ['P', '-', .. var code] ? Projects.FindProject(code) : Tasks.FindTask(Key);
}
```

The same rule applies to a span from an `out` argument. A span that only the condition reads is fine, as in `Key.AsSpan() is var text && text.Length > 2`. When the variable becomes a ref struct only through generated code, the build reports [FOAM206](./foam206.md#generated-code-makes-a-variable-a-ref-struct) instead.

## A call does not resolve to a plan operation

If the message points to a qualified call or a method group, check that it refers to the intended Foam factory. An alias or a competing extension can keep Foam from resolving the call. Call the factory through its group. If an extension call also reports [FOAM206](./foam206.md), check which method C# selected before choosing a replacement. When Foam recognizes an imported factory but cannot infer type arguments it can use in the plan, it reports FOAM206 at the call, including a nested call.

## A member of the composition hides a Foam operation

C# looks for a bare name among the composition's members and inputs before it looks at `using static Foam.Flow`. A method or an input with the name of a Foam operation, such as `Validate`, `WhenAll` or `Ok`, therefore takes the call, also when a step of yours has that name too. Here the input `Validate` hides `Flow.Validate`, and C# also reports CS0149:

```csharp
using Foam;
using static Foam.Flow;

namespace App;

public sealed record Blank(string Field);

public static partial class Registrations
{
    [Step]
    public sealed partial record ParseName(string Name)
    {
        private Result<string> Execute() => Name.Length > 0 ? Ok(Name) : Error(new Blank("name"));
    }
}

public static partial class Registrations
{
    [Step]
    public sealed partial record ParseCity(string City)
    {
        private Result<string> Execute() => City.Length > 0 ? Ok(City) : Error(new Blank("city"));
    }
}

[Step]
public sealed partial record Register(string Name, string City, bool Validate)
{
    private IStep<string> Execute()
        => Validate(Registrations.ParseName(Name), Registrations.ParseCity(City)).Map((name, city) => name + ", " + city);
}
```

```text wrap
'App.Register' cannot compose 'Validate(Registrations.ParseName(Name), Registrations.ParseCity(City))'. C# finds the member 'Validate' of 'App.Register' before 'Flow.Validate'. Write 'Flow.Validate(...)'. See https://chillicream.com/docs/foam/diagnostics/foam201 or docs/diagnostics/foam201.md in the Foam package.
```

Qualify the call. The member keeps its name.

```csharp
using Foam;
using static Foam.Flow;

namespace App;

public sealed record Blank(string Field);

public static partial class Registrations
{
    [Step]
    public sealed partial record ParseName(string Name)
    {
        private Result<string> Execute() => Name.Length > 0 ? Ok(Name) : Error(new Blank("name"));
    }
}

public static partial class Registrations
{
    [Step]
    public sealed partial record ParseCity(string City)
    {
        private Result<string> Execute() => City.Length > 0 ? Ok(City) : Error(new Blank("city"));
    }
}

[Step]
public sealed partial record Register(string Name, string City, bool Validate)
{
    private IStep<string> Execute()
        => Flow.Validate(Registrations.ParseName(Name), Registrations.ParseCity(City)).Map((name, city) => name + ", " + city);
}
```

When the member also hides a step of yours that can take the arguments, you may have meant that step. The message then names the factory of the step too:

```csharp
using Foam;
using static Foam.Flow;
using static App.RegistrationsExtensions;

namespace App;

public sealed record Blank(string Field);

public static partial class Registrations
{
    [Step]
    public sealed partial record Validate(string Email)
    {
        private Result<string> Execute() => Email.Length > 0 ? Ok(Email) : Error(new Blank("email"));
    }
}

[Step]
public sealed partial record Register(bool Validate, string Email)
{
    private IStep<string> Execute() => Validate(Email);
}
```

```text wrap
'App.Register' cannot compose 'Validate(Email)'. C# finds the member 'Validate' of 'App.Register' before 'Flow.Validate'. Write 'Flow.Validate(...)' for Foam's operation, or 'global::App.Registrations.Validate(...)' for the step 'App.Registrations.Validate'. See https://chillicream.com/docs/foam/diagnostics/foam201 or docs/diagnostics/foam201.md in the Foam package.
```

For the step, write `Registrations.Validate(Email)`.

```csharp
using Foam;
using static Foam.Flow;
using static App.RegistrationsExtensions;

namespace App;

public sealed record Blank(string Field);

public static partial class Registrations
{
    [Step]
    public sealed partial record Validate(string Email)
    {
        private Result<string> Execute() => Email.Length > 0 ? Ok(Email) : Error(new Blank("email"));
    }
}

[Step]
public sealed partial record Register(bool Validate, string Email)
{
    private IStep<string> Execute() => Registrations.Validate(Email);
}
```

## A member of the composition hides a step

A composition can have a method with the same name as a step that it calls. C# looks for a bare name among the members of the composition before it looks at `using static App.UsersExtensions`, so the call runs the method and not the step. Here `GetName(Id)` was meant for the step, but it calls the ordinary helper:

```csharp
using Foam;
using static App.UsersExtensions;
using static Foam.Flow;

namespace App;

public static partial class Users
{
    [Step]
    public sealed partial record GetName(int Id)
    {
        private string Execute() => $"User {Id}";
    }
}

[Step]
public sealed partial record Welcome(int Id)
{
    private IStep<string> Execute() => GetName(Id).Map(name => $"Welcome, {name}");

    internal static IStep<string> GetName(int id) => Ok("guest");
}
```

```text wrap
'App.Welcome' cannot compose 'GetName(Id)'. C# finds 'App.Welcome.GetName(int)' before the step 'App.Users.GetName'. Write 'global::App.Users.GetName(...)' for the step, or rename the other member. See https://chillicream.com/docs/foam/diagnostics/foam201 or docs/diagnostics/foam201.md in the Foam package.
```

Rename the method or call `Users.GetName(Id)` through its group:

```csharp
using Foam;
using static Foam.Flow;

namespace App;

public static partial class Users
{
    [Step]
    public sealed partial record GetName(int Id)
    {
        private string Execute() => $"User {Id}";
    }
}

[Step]
public sealed partial record Welcome(int Id)
{
    private IStep<string> Execute() => Users.GetName(Id).Map(name => $"Welcome, {name}");

    internal static IStep<string> GetName(int id) => Ok("guest");
}
```

Other names can take the call too: an inherited method, a method from another `using static` that fits the arguments better, or a variable that holds a delegate, such as the lambda parameter in `Then(GetName => GetName(Id))`. The same two fixes work.

An editor also shows [FOAM206](./foam206.md#a-member-hides-a-factory) at the call. When the method returns the step record itself and the record has no type parameters, FOAM206 is the only error.

## A step of your own has the name of a Foam operation

A step of yours with the name of a Foam operation wins over `using static Foam.Flow` too: Foam reads a bare call as a call of your step. When your step has an input for every argument but cannot take the values, C# gives the call to `Flow`. Foam reports FOAM201 and does not generate the plan of the composition. Here `Registrations.Validate` takes two strings, and the call was meant to validate two steps:

```csharp
using Foam;
using static Foam.Flow;
using static App.RegistrationsExtensions;

namespace App;

public sealed record Blank(string Field);

public static partial class Registrations
{
    [Step]
    public sealed partial record Validate(string Name, string City)
    {
        private Result<string> Execute() => Name.Length > 0 && City.Length > 0 ? Ok(Name) : Error(new Blank("address"));
    }
}

public static partial class Registrations
{
    [Step]
    public sealed partial record ParseName(string Name)
    {
        private Result<string> Execute() => Name.Length > 0 ? Ok(Name) : Error(new Blank("name"));
    }
}

public static partial class Registrations
{
    [Step]
    public sealed partial record ParseCity(string City)
    {
        private Result<string> Execute() => City.Length > 0 ? Ok(City) : Error(new Blank("city"));
    }
}

[Step]
public sealed partial record Register(string Name, string City)
{
    private IStep<(string, string)> Execute() => Validate(Registrations.ParseName(Name), Registrations.ParseCity(City));
}
```

```text wrap
'App.Register' cannot compose 'Validate(Registrations.ParseName(Name), Registrations.ParseCity(City))'. The step 'App.Registrations.Validate' hides 'Flow.Validate' and cannot take these arguments. Write 'Flow.Validate(...)' for Foam's operation, or pass arguments that 'App.Registrations.Validate' accepts. See https://chillicream.com/docs/foam/diagnostics/foam201 or docs/diagnostics/foam201.md in the Foam package.
```

`Flow.Validate(...)` always reaches Foam's operation. Your step keeps its name. If you meant your step, pass it two strings.

```csharp
using Foam;
using static Foam.Flow;
using static App.RegistrationsExtensions;

namespace App;

public sealed record Blank(string Field);

public static partial class Registrations
{
    [Step]
    public sealed partial record Validate(string Name, string City)
    {
        private Result<string> Execute() => Name.Length > 0 && City.Length > 0 ? Ok(Name) : Error(new Blank("address"));
    }
}

public static partial class Registrations
{
    [Step]
    public sealed partial record ParseName(string Name)
    {
        private Result<string> Execute() => Name.Length > 0 ? Ok(Name) : Error(new Blank("name"));
    }
}

public static partial class Registrations
{
    [Step]
    public sealed partial record ParseCity(string City)
    {
        private Result<string> Execute() => City.Length > 0 ? Ok(City) : Error(new Blank("city"));
    }
}

[Step]
public sealed partial record Register(string Name, string City)
{
    private IStep<(string, string)> Execute() => Flow.Validate(Registrations.ParseName(Name), Registrations.ParseCity(City));
}
```

When an argument has no input on your step, Foam reports [FOAM204](./foam204.md#a-step-of-your-own-has-the-name-of-a-foam-operation) instead.

## A referenced step's constructor cannot be verified

If the message points to `new` on a step from another assembly, call it through its group. If the step is visible only through an assembly alias, make sure Foam can also resolve the types in its contract, such as its declared errors.

For a hand-written step, Foam also rejects `new` when a factory requires a condition that the constructor does not declare. In this library, the `Label` factory requires `May` for `value`:

```csharp
using Foam;

namespace Library;

public sealed class May;

[StepContract]
public sealed record Label(IStep<int> Next, int Value) : IStep<int>
{
    private static readonly Plan<Label, int> s_plan = new(
        PlanNode.LeafAsync<Label, int>(static (ref step, _) => new(Flow.Ok(step.Value)), CallContract.Empty, []));

    IPlan<int> IStep<int>.Plan => s_plan;
}

public static class LabelStepExtensions
{
    [StepFactory]
    public static Label Label(this IStep<int> next, [Requires<May>] int value) => new(next, value);
}
```

A composition in a different project calls the constructor directly:

```csharp
using Foam;

namespace App;

[Step]
public sealed partial record Report(int Value)
{
    private IStep<int> Execute() => new Library.Label(Flow.Ok(0), Value);
}
```

```text wrap
'App.Report' cannot compose 'new Library.Label(Flow.Ok(0), Value)'. The constructor does not match factory 'Library.LabelStepExtensions.Label', which declares requirements. Use the 'Library.LabelStepExtensions.Label' factory and prove the conditions it requires. Do not cast the expression to 'IStep<T>' to hide its shape. See https://chillicream.com/docs/foam/diagnostics/foam201 or docs/diagnostics/foam201.md in the Foam package.
```

Import `Library` and use `Flow.Ok(0).Label(Value)` after proving `May` for `Value`.

## A hand-written step hides another step

A hand-written step can be read from a field, input, property, or collection element. A constructor or index expression that creates a step inside another expression can hide a condition or an error from the plan. For example, Foam cannot verify the nested call in `new Forwarded(Projects.Write.Rename(project, name))` when `Forwarded` is hand-written. Compose `Projects.Write.Rename` directly or pass it as the `IStep<T>` child of a Foam wrapper.

## A composition has no plan

If the message says the called step has no liftable composition plan, fix the underlying diagnostic on that step before changing the caller. If the message names your own `Execute`, check the other diagnostics for that composition. Recursion is supported, but a step that never returns or a wrapper that participates in a cycle can report [FOAM203: Endless recursion](./foam203.md). These missing-plan messages accompany an underlying diagnostic.

## Analysis of a recursive group hits its round limit

Foam analyzes recursive steps together until their contracts stop changing. If the internal round limit is reached before that happens, the generator reports FOAM201 with a different message:

```text wrap
Foam could not finish analysing the recursive steps 'First', 'Second'. This is a limit of Foam, not an error in this code. Report it with these steps. See https://chillicream.com/docs/foam/diagnostics/foam201 or docs/diagnostics/foam201.md in the Foam package.
```

The message lists up to five step names and notes any remaining steps. Include the recursive steps when reporting the issue.

## A `MapError` switch has no natural result type

A switch whose only arm is `_ => default` does not give Foam a type for the new error. The diagnostic reports `The MapError switch has no natural result type.` and offers `Write the error type: '(MyError)...'.` Give the arm a concrete error type, for example `_ => (MyError)default` when `MyError` is a value type, or return a new error instance.

## The C# compiler fails on a pattern

The C# compiler throws when it matches a value of a union type with a pattern that asks for a type, then for `object`, and then for a part, such as `value is Pair and object and (7, 1)`. The failure can also break later compilations in the same editor or build server. Foam therefore does not analyze a composition with such a pattern:

```text wrap
'Composition' cannot compose 'Pair and object and (7, 1)'. The C# compiler fails when it analyzes a pattern in this expression. Remove 'object' from behind the type that the pattern tests for, for example write 'Pair and (7, 1)' for 'Pair and object and (7, 1)'. See https://chillicream.com/docs/foam/diagnostics/foam201 or docs/diagnostics/foam201.md in the Foam package.
```

Change the pattern as the message says. Do not move it into a leaf, because the compiler fails there as well.

## The source of a typed `from` has no type yet

A typed `from` needs a source type while Foam builds the plan. Here the array's type depends on the value of `ReadQuantity`, whose factory is still being generated.

```csharp
using System.Linq;
using Foam;

namespace Orders;

public static partial class Items
{
    [Step]
    public sealed partial record ReadQuantity(int Value)
    {
        private int Execute() => Value;
    }
}

[Step]
public sealed partial record SelectQuantity(bool UseReadQuantity)
{
    private IStep<int> Execute()
        => Items.ReadQuantity(7).Map(quantity =>
            (from int adjustment in new[] { 1 }
             from int y in UseReadQuantity ? new[] { quantity } : new[] { 3 }
             select y + adjustment).Single());
}
```

```text wrap
'Orders.SelectQuantity' cannot compose 'UseReadQuantity ? new[] { quantity } : new[] { 3 }'. C# finds no type for the source of 'from int y' yet. Write 'from y in ...' without the type, or cast the whole source to its type. See https://chillicream.com/docs/foam/diagnostics/foam201 or docs/diagnostics/foam201.md in the Foam package.
```

Leave out the type of `y` and let C# infer it:

```csharp
using System.Linq;
using Foam;

namespace Orders;

public static partial class Items
{
    [Step]
    public sealed partial record ReadQuantity(int Value)
    {
        private int Execute() => Value;
    }
}

[Step]
public sealed partial record SelectQuantity(bool UseReadQuantity)
{
    private IStep<int> Execute()
        => Items.ReadQuantity(7).Map(quantity =>
            (from int adjustment in new[] { 1 }
             from y in UseReadQuantity ? new[] { quantity } : new[] { 3 }
             select y + adjustment).Single());
}
```

Or keep `from int y` and cast the entire conditional expression to `int[]`:

```csharp
using System.Linq;
using Foam;

namespace Orders;

public static partial class Items
{
    [Step]
    public sealed partial record ReadQuantity(int Value)
    {
        private int Execute() => Value;
    }
}

[Step]
public sealed partial record SelectQuantity(bool UseReadQuantity)
{
    private IStep<int> Execute()
        => Items.ReadQuantity(7).Map(quantity =>
            (from int adjustment in new[] { 1 }
             from int y in (int[])(UseReadQuantity ? new[] { quantity } : new[] { 3 })
             select y + adjustment).Single());
}
```

# What not to do

Do not cast the expression to `IStep<T>` to hide its shape. The cast changes the C# type at the call site; it does not give Foam a plan for the expression.

`Assume` does not belong in a composition, and moving it into a leaf does not prove the condition: compose the check before the step that needs it.

# Related

- [FOAM102](./foam102.md): `Execute` is missing or has an unsupported member shape.
- [FOAM202, FOAM203, FOAM206, and FOAM210–FOAM219](./index.md#composition): more specific composition errors, including unresolved calls, step-returning helpers, and unsupported query clauses.
- [FOAM509–FOAM511](./index.md#scopes-and-resources): more specific errors for `Provide`, `Using`, and cancellation handlers.
