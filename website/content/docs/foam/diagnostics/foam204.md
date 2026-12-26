---
title: "FOAM204"
metaTitle: "FOAM204: Unmatched step argument - Foam"
description: "Unmatched step argument: what this Foam build error means and how to fix it."
---

**Unmatched step argument.** This is a build error.

# What you saw

```text wrap
'new Read(Id, 5)' cannot bind argument '5'. 'App.Read' accepts 'Id'. Match that argument to the declared input list. See https://chillicream.com/docs/foam/diagnostics/foam204 or docs/diagnostics/foam204.md in the Foam package.
```

# Why it fires

Foam matches each argument to a positional input on the selected step, by position for an unlabeled argument or by name for a labeled one. If there is no match, Foam cannot tell which input would receive the value. A factory method group used as a continuation also needs an input for the previous step's result.

# How to fix it

## The call passes an extra positional argument

`Read` has one input, so there is no second slot for `5`. C# also reports CS1729 for this constructor call.

```csharp
using Foam;

namespace App;

[Step]
public sealed partial record Read(int Id)
{
    private Result<int> Execute() => Flow.Ok(Id);
}

[Step]
public sealed partial record Inspect(int Id)
{
    private IStep<int> Execute() => new Read(Id, 5);
}
```

Remove the extra argument. The constructor example isolates FOAM204; the corrected code calls the factory, `Read(Id)`. If the step needs the extra value, declare an input for it and use it in the step.

```csharp
using Foam;
using static App.Steps;

namespace App;

[Step]
public sealed partial record Read(int Id)
{
    private Result<int> Execute() => Flow.Ok(Id);
}

[Step]
public sealed partial record Inspect(int Id)
{
    private IStep<int> Execute() => Read(Id);
}
```

## The argument label does not match an input

The input is named `Id`, not `key`. C# also reports CS1739.

```csharp
using Foam;

namespace App;

[Step]
public sealed partial record Read(int Id)
{
    private Result<int> Execute() => Flow.Ok(Id);
}

[Step]
public sealed partial record Inspect(int Id)
{
    private IStep<int> Execute() => new Read(key: Id);
}
```

Call the factory, `Read(id: Id)`: the factory lowercases the first letter of the input's name. A constructor call uses the declared name, `Id`.

```csharp
using Foam;
using static App.Steps;

namespace App;

[Step]
public sealed partial record Read(int Id)
{
    private Result<int> Execute() => Flow.Ok(Id);
}

[Step]
public sealed partial record Inspect(int Id)
{
    private IStep<int> Execute() => Read(id: Id);
}
```

A factory call such as `Steps.Read(Id, 5)` reports FOAM204 in the same way, next to the C# error. In a wrapper extension call such as `step.Retry(...)`, the receiver fills the first input and appears as `next` in the accepted input list. If a step with the same name in another namespace takes the arguments of a bare call, Foam also reports [FOAM210](./foam210.md#only-a-step-in-another-namespace-takes-the-arguments), which names the missing import.

## The call is unfinished

An empty slot beyond the input list, as in `Steps.Read(Id, )`, appears as `missing expression`. This form also reports [FOAM217](./foam217.md) and CS1525. If no input belongs there, remove the comma: `Steps.Read(Id)`.

## A factory with no inputs is passed as a method group

In `Then(Steps.ReadDefault)`, the continuation would pass the previous result to `ReadDefault`, which has no inputs. Foam describes that implicit argument as `missing expression`. C# also reports CS1503 and CS0123.

```csharp
using Foam;

namespace App;

[Step]
public sealed partial record ReadDefault
{
    private Result<int> Execute() => Flow.Ok(1);
}

[Step]
public sealed partial record Inspect(int Id)
{
    private IStep<int> Execute() => Flow.Ok(Id).Then(Steps.ReadDefault);
}
```

If the next step does not need the previous result, ignore it in a lambda and call the factory with no arguments. If the step should use that result, declare an input for it instead.

```csharp
using Foam;
using static App.Steps;

namespace App;

[Step]
public sealed partial record ReadDefault
{
    private Result<int> Execute() => Flow.Ok(1);
}

[Step]
public sealed partial record Inspect(int Id)
{
    private IStep<int> Execute() => Flow.Ok(Id).Then(_ => ReadDefault());
}
```

The same mismatch can happen with `Do` (CS0411 and CS0123 here). Use a lambda to call the parameterless factory while still keeping the previous result.

```csharp
using Foam;

namespace App;

[Step]
public sealed partial record RecordRead
{
    private Result<Unit> Execute() => Flow.Ok();
}

[Step]
public sealed partial record Inspect(int Id)
{
    private IStep<int> Execute() => Flow.Ok(Id).Do(Steps.RecordRead);
}
```

```csharp
using Foam;
using static App.Steps;

namespace App;

[Step]
public sealed partial record RecordRead
{
    private Result<Unit> Execute() => Flow.Ok();
}

[Step]
public sealed partial record Inspect(int Id)
{
    private IStep<int> Execute() => Flow.Ok(Id).Do(_ => RecordRead());
}
```

## A step of your own has the name of a Foam operation

A step of yours with the name of a Foam operation, such as `Validate` or `WhenAll`, wins over `using static Foam.Flow`: Foam reads a bare call as a call of your step. A call that was meant for Foam then has arguments that your step does not take. In this example your factory does not take two arguments, so C# binds the call to `Flow.Validate`. Foam reports FOAM204 and does not generate the plan of `Register`. When your step has an input for every argument but cannot take the values, Foam reports [FOAM201](./foam201.md#a-step-of-your-own-has-the-name-of-a-foam-operation) instead.

```csharp
using Foam;
using static Foam.Flow;
using static App.Steps;

namespace App;

public sealed record Blank(string Field);

[Step]
public sealed partial record Validate(string Order)
{
    private Result<string> Execute() => Order.Length > 0 ? Ok(Order) : Error(new Blank("order"));
}

[Step]
public sealed partial record ParseName(string Name)
{
    private Result<string> Execute() => Name.Length > 0 ? Ok(Name) : Error(new Blank("name"));
}

[Step]
public sealed partial record ParseCity(string City)
{
    private Result<string> Execute() => City.Length > 0 ? Ok(City) : Error(new Blank("city"));
}

[Step]
public sealed partial record Register(string Name, string City)
{
    private IStep<(string, string)> Execute() => Validate(ParseName(Name), ParseCity(City));
}
```

```text wrap
'Validate(ParseName(Name), ParseCity(City))' cannot bind argument 'ParseCity(City)'. 'App.Validate' accepts 'Order'. Match that argument to the declared input list, or write 'Flow.Validate(...)' for Foam's operation. See https://chillicream.com/docs/foam/diagnostics/foam204 or docs/diagnostics/foam204.md in the Foam package.
```

`Flow.Validate(...)` always reaches Foam's operation. Your step keeps its name.

```csharp
using Foam;
using static Foam.Flow;
using static App.Steps;

namespace App;

public sealed record Blank(string Field);

[Step]
public sealed partial record Validate(string Order)
{
    private Result<string> Execute() => Order.Length > 0 ? Ok(Order) : Error(new Blank("order"));
}

[Step]
public sealed partial record ParseName(string Name)
{
    private Result<string> Execute() => Name.Length > 0 ? Ok(Name) : Error(new Blank("name"));
}

[Step]
public sealed partial record ParseCity(string City)
{
    private Result<string> Execute() => City.Length > 0 ? Ok(City) : Error(new Blank("city"));
}

[Step]
public sealed partial record Register(string Name, string City)
{
    private IStep<(string, string)> Execute() => Flow.Validate(ParseName(Name), ParseCity(City));
}
```

A method or an input of the composition with such a name hides the operation as well, and Foam reports [FOAM201](./foam201.md#a-member-of-the-composition-hides-a-foam-operation).

## The wrapper takes only reference types

A generic wrapper with `where T : class` cannot wrap a child that returns a value type. C# also reports CS0452 at the call.

```csharp
using Foam;
using static Foam.Flow;
using static App.Steps;

namespace App;

public sealed record Missing(int Id);

[Step]
public sealed partial record OrNull<T>(IStep<T> Next) where T : class
{
    private IStep<T?> Execute() => Next.Map(value => (T?)value).OrElse(_ => Ok<T?>(null));
}

[Step]
public sealed partial record CountTasks(int Id)
{
    private Result<int> Execute() => Id < 10 ? Ok(3) : Error(new Missing(Id));
}

[Step]
public sealed partial record FindTaskCount(int Id)
{
    private IStep<string?> Execute() => OrNull(CountTasks(Id)).Map(count => count?.ToString());
}
```

```text wrap
'OrNull(CountTasks(Id))' cannot bind argument 'CountTasks(Id)'. The wrapper takes a child that returns a reference type. This one returns 'int'. Map the child to a reference type, or use a wrapper without 'where T : class'. See https://chillicream.com/docs/foam/diagnostics/foam204 or docs/diagnostics/foam204.md in the Foam package.
```

Map the value to a reference type inside the wrapper's child:

```csharp
using Foam;
using static Foam.Flow;
using static App.Steps;

namespace App;

public sealed record Missing(int Id);

[Step]
public sealed partial record OrNull<T>(IStep<T> Next) where T : class
{
    private IStep<T?> Execute() => Next.Map(value => (T?)value).OrElse(_ => Ok<T?>(null));
}

[Step]
public sealed partial record CountTasks(int Id)
{
    private Result<int> Execute() => Id < 10 ? Ok(3) : Error(new Missing(Id));
}

[Step]
public sealed partial record FindTaskCount(int Id)
{
    private IStep<string?> Execute() => OrNull(CountTasks(Id).Map(count => count.ToString()));
}
```

# Related

- [FOAM105: Non-value step input](./foam105.md) and [FOAM106: Factory parameter name collision](./foam106.md): the problem is in the input declaration.
- [FOAM206: Unexpected operation binding](./foam206.md): C# did not select the operation Foam analyzed.
- [FOAM404: Unnamed postcondition argument](./foam404.md): the input matches, but Foam has no named value to attach the fact to.
- [FOAM508: Omitted wrapper child](./foam508.md): the call omits the wrapper's child step.
- [Compose steps](../composition/then-do-map.md#do): pass a result to the next step.
