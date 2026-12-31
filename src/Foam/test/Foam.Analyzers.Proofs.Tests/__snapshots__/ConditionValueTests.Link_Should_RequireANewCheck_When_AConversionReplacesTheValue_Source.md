# Link_Should_RequireANewCheck_When_AConversionReplacesTheValue

## Input · Prices.cs

```csharp
using Foam;
using static Foam.Flow;
namespace Prices;

public interface IAmount
{
    int Value { get; }
}
public sealed record Cents(int Value) : IAmount
{
    public static implicit operator Dollars(Cents cents) => new(cents.Value / 100);
}
public sealed record Dollars(int Value);
public sealed record Magnitude(int Value)
{
    public static implicit operator Magnitude(Cents cents) => new(System.Math.Max(1, cents.Value));
}
public sealed record NonPositive;
public sealed class Positive;

public static partial class S
{
    [Step] public sealed partial record Check([Ensures<Positive>] Cents Amount)
    {
        private static bool IsPositive([Proves<Positive>] Cents amount) => amount.Value > 0;

        private IStep<Unit> Execute() => IsPositive(Amount) ? Ok() : Error(new NonPositive());
    }
    [Step] public sealed partial record CheckWhole([Ensures<Positive>] Dollars Amount)
    {
        private static bool IsPositive([Proves<Positive>] Dollars amount) => amount.Value > 0;

        private IStep<Unit> Execute() => IsPositive(Amount) ? Ok() : Error(new NonPositive());
    }
    [Step] public sealed partial record CheckMagnitude([Ensures<Positive>] Magnitude Amount)
    {
        private static bool IsPositive([Proves<Positive>] Magnitude amount) => amount.Value > 0;

        private IStep<Unit> Execute() => IsPositive(Amount) ? Ok() : Error(new NonPositive());
    }
    [Step] public sealed partial record Read([Requires<Positive>] Cents Amount)
    {
        private Result<int> Execute() => Ok(Amount.Value);
    }
    [Step] public sealed partial record ReadWhole([Requires<Positive>] Dollars Amount)
    {
        private Result<int> Execute() => Ok(Amount.Value);
    }
    [Step] public sealed partial record ReadAmount([Requires<Positive>] IAmount Amount)
    {
        private Result<int> Execute() => Ok(Amount.Value);
    }
}
```

## Input · Steps.cs

```csharp
using Foam;
using Prices;
using static Foam.Flow;
using static Prices.SExtensions;
namespace Billing;
[Step] public sealed partial record Factory(Cents Amount)
{
    private IStep<int> Execute() => Check(Amount).Then(_ => ReadWhole(Amount!));
}

[Step] public sealed partial record Constructor(Cents Amount)
{
    private IStep<int> Execute() => new S.Check(Amount).Then(_ => new S.ReadWhole((Dollars)Amount));
}

[Step] public sealed partial record MapProjection(Cents Amount)
{
    private IStep<int> Execute()
        => Ok(Amount).Do(value => Check(value))
            .Map<Cents, Dollars>(value => value!).Then(value => ReadWhole(value));
}

[Step] public sealed partial record OkPayload(Cents Amount)
{
    private IStep<int> Execute()
        => Check(Amount).Then(_ => Ok<Dollars>(Amount)).Then(value => ReadWhole(value));
}

[Step] public sealed partial record QueryPredicate(Cents Amount)
{
    private IStep<int> Execute()
        => from value in Ok(Amount)
           where CheckMagnitude(value)
           from result in Read(value)
           select result;
}
```

## Diagnostics

```json
[
  {
    "Id": "FOAM401",
    "Title": "Missing input condition",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (7,70)-(7,77)",
    "MessageFormat": "{0}",
    "Message": "'ReadWhole(Amount!)' requires 'Positive' on input 'Amount' with value 'Amount!'. Check the same value before the call using 'Prices.S.CheckWhole': 'global::Foam.Flow.Ok<global::Prices.Dollars>(Amount!).Do(checkedValue => global::Prices.S.CheckWhole(checkedValue)).Then(checkedValue => ReadWhole(checkedValue))'. Do not assign to the checked name in Execute. A written name carries no facts. See https://chillicream.com/docs/foam/diagnostics/foam401 or docs/diagnostics/foam401.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "Prices.S.CheckWhole",
      "foam.docs": "docs/diagnostics/foam401.md",
      "foam.fact": "global::Prices.Positive",
      "foam.fix": "",
      "foam.input": "Amount",
      "foam.step": "Prices.S.ReadWhole"
    }
  },
  {
    "Id": "FOAM401",
    "Title": "Missing input condition",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (12,82)-(12,97)",
    "MessageFormat": "{0}",
    "Message": "'new S.ReadWhole((Dollars)Amount)' requires 'Positive' on input 'Amount' with value '(Dollars)Amount'. Check the same value before the call using 'Prices.S.CheckWhole': 'global::Foam.Flow.Ok((Dollars)Amount).Do(checkedValue => global::Prices.S.CheckWhole(checkedValue)).Then(checkedValue => new S.ReadWhole(checkedValue))'. Do not assign to the checked name in Execute. A written name carries no facts. See https://chillicream.com/docs/foam/diagnostics/foam401 or docs/diagnostics/foam401.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "Prices.S.CheckWhole",
      "foam.docs": "docs/diagnostics/foam401.md",
      "foam.fact": "global::Prices.Positive",
      "foam.fix": "",
      "foam.input": "Amount",
      "foam.step": "Prices.S.ReadWhole"
    }
  },
  {
    "Id": "FOAM401",
    "Title": "Missing input condition",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (19,74)-(19,79)",
    "MessageFormat": "{0}",
    "Message": "'ReadWhole(value)' requires 'Positive' on input 'Amount' with value 'value'. Check the same value before the call using 'Prices.S.CheckWhole': 'global::Foam.Flow.Ok(value).Do(checkedValue => global::Prices.S.CheckWhole(checkedValue)).Then(checkedValue => ReadWhole(checkedValue))'. Do not assign to the checked name in Execute. A written name carries no facts. See https://chillicream.com/docs/foam/diagnostics/foam401 or docs/diagnostics/foam401.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "Prices.S.CheckWhole",
      "foam.docs": "docs/diagnostics/foam401.md",
      "foam.fact": "global::Prices.Positive",
      "foam.fix": "",
      "foam.input": "Amount",
      "foam.step": "Prices.S.ReadWhole"
    }
  },
  {
    "Id": "FOAM401",
    "Title": "Missing input condition",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (25,80)-(25,85)",
    "MessageFormat": "{0}",
    "Message": "'ReadWhole(value)' requires 'Positive' on input 'Amount' with value 'value'. Check the same value before the call using 'Prices.S.CheckWhole': 'global::Foam.Flow.Ok(value).Do(checkedValue => global::Prices.S.CheckWhole(checkedValue)).Then(checkedValue => ReadWhole(checkedValue))'. Do not assign to the checked name in Execute. A written name carries no facts. See https://chillicream.com/docs/foam/diagnostics/foam401 or docs/diagnostics/foam401.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "Prices.S.CheckWhole",
      "foam.docs": "docs/diagnostics/foam401.md",
      "foam.fact": "global::Prices.Positive",
      "foam.fix": "",
      "foam.input": "Amount",
      "foam.step": "Prices.S.ReadWhole"
    }
  },
  {
    "Id": "FOAM401",
    "Title": "Missing input condition",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (33,31)-(33,36)",
    "MessageFormat": "{0}",
    "Message": "'Read(value)' requires 'Positive' on input 'Amount' with value 'value'. Check the same value before the call using 'Prices.S.Check': '(from checkedValue in global::Foam.Flow.Ok(value) where global::Prices.S.Check(checkedValue) from checkedResult in Read(checkedValue) select checkedResult)'. Do not assign to the checked name in Execute. A written name carries no facts. See https://chillicream.com/docs/foam/diagnostics/foam401 or docs/diagnostics/foam401.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "Prices.S.Check",
      "foam.docs": "docs/diagnostics/foam401.md",
      "foam.fact": "global::Prices.Positive",
      "foam.fix": "",
      "foam.input": "Amount",
      "foam.step": "Prices.S.Read"
    }
  }
]
```

## Output · Foam.Composition.Prices.S.Check.g.cs

```csharp
// <auto-generated/>
#nullable enable
#nullable disable warnings
#pragma warning disable CS1591, CS0612, CS0618
namespace Prices
{
    public static partial class SExtensions
    {
        extension(global::Prices.S)
        {
            [global::Foam.StepFactoryAttribute]
            public static global::Prices.S.Check Check([global::Foam.EnsuresAttribute<global::Prices.Positive>] global::Prices.Cents amount)
                => new global::Prices.S.Check(amount);
        }
    }

    partial class S
    {
        [global::Foam.StepContractAttribute(typeof(global::Prices.NonPositive))]
        partial record Check : global::Foam.IStep<global::Foam.Unit, Check.Error>, global::Foam.ITypedStep<global::Foam.Unit, Check.Result>
        {
            [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
            [global::System.Runtime.CompilerServices.CompilerGenerated]
            public static implicit operator global::Foam.Result<global::Foam.Unit>(Check step) => global::Foam.Flow.Ok((global::Foam.IStep<global::Foam.Unit>)step);
            [global::System.Runtime.CompilerServices.Union]
            public readonly struct Error : Error.IUnionMembers
            {
                private readonly byte _tag;
                private readonly object? _reference;

                private Error(object? value, byte tag)
                {
                    _reference = value;
                    _tag = value is null ? (byte)0 : tag;
                }

                object? IUnionMembers.Value => _tag switch
                {
                    1 => _reference,
                    _ => null,
                };
                bool IUnionMembers.HasValue => _tag != 0;

                bool IUnionMembers.TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value)
                {
                    if (_reference is global::Prices.NonPositive reference)
                    {
                        value = reference;
                        return true;
                    }
                    value = default!;
                    return false;
                }

                public interface IUnionMembers
                {
                    object? Value { get; }
                    bool HasValue { get; }
                    bool TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value);

                    static Error Create(global::Prices.NonPositive value) => new(value, 1);
                }
            }
            public static global::Foam.StepReplacement Replace(global::System.Func<Check, global::Foam.StepContext, global::System.Threading.Tasks.ValueTask<Result>> replacement)
            {
                global::System.ArgumentNullException.ThrowIfNull(replacement);

                return new global::Foam.StepReplacement.For<Check, global::Foam.Unit>(
                    [global::System.Diagnostics.StackTraceHidden] async (step, context) => (await replacement(step, context).ConfigureAwait(false)).ToResult());
            }
            [global::System.Runtime.CompilerServices.Union]
            public readonly struct Result : Result.IUnionMembers, global::Foam.IStepResult<Result, global::Foam.Unit>
            {
                private readonly byte _tag;
                private readonly object? _reference;
                private readonly global::Foam.Unit _case1;

                private Result(object? value, byte tag)
                {
                    _reference = value;
                    _tag = value is null ? (byte)0 : tag;
                }
                private Result(global::Foam.Unit value)
                {
                    _case1 = value;
                    _tag = 1;
                }

                object IUnionMembers.Value => _tag switch
                {
                    1 => _case1,
                    2 => _reference,
                    _ => (object?)null,
                };
                bool IUnionMembers.HasValue => _tag != 0;

                bool IUnionMembers.TryGetValue(out global::Foam.Unit value)
                {
                    value = _tag == 1 ? _case1 : default!;
                    return _tag == 1;
                }

                bool IUnionMembers.TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value)
                {
                    if (_tag != 1 && _reference is global::Prices.NonPositive reference)
                    {
                        value = reference;
                        return true;
                    }
                    value = default!;
                    return false;
                }

                public bool IsOk => _tag == 1;
                public global::Foam.Unit Value => IsOk ? _case1 : throw new global::System.InvalidOperationException("The step failed. Read Error, or check IsOk first.");

                public bool TryGetValue(out global::Foam.Unit value)
                {
                    value = IsOk ? _case1 : default!;
                    return IsOk;
                }

                public global::Prices.S.Check.Error Error
                {
                    get
                    {
                        if (_tag == 2) return (global::Prices.NonPositive)_reference!;
                        return default;
                    }
                }

                public bool TryGetError(out global::Prices.S.Check.Error error)
                {
                    error = Error;
                    return _tag > 1;
                }

                public global::Foam.Result<global::Foam.Unit> ToResult() => _tag switch
                {
                    1 => global::Foam.Flow.Ok<global::Foam.Unit>(_case1),
                    2 => global::Foam.Flow.Error((global::Prices.NonPositive)_reference!),
                    _ => throw new global::System.InvalidOperationException("The replacement returned no outcome."),
                };

                public static Result From(global::Foam.Result<global::Foam.Unit> result)
                {
                    if (result.IsOk) return new Result(result.Value);
                    var failure = result.Error;
                    if (failure.Type == typeof(global::Prices.NonPositive)) return new Result((global::Prices.NonPositive)failure.Value, 2);
                    throw new global::System.InvalidOperationException($"Unexpected failure '{result.Error.Type}' in Prices.S.Check.");
                }

                public interface IUnionMembers
                {
                    object Value { get; }
                    bool HasValue { get; }
                    bool TryGetValue(out global::Foam.Unit value);
                    bool TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value);

                    static Result Create(global::Foam.Unit value) => new(value);
                    static Result Create(global::Prices.NonPositive value) => new(value, 2);
                }
            }
            public static global::Foam.Plan<global::Prices.S.Check, global::Foam.Unit> Plan => __FoamPlanHolder.Plan;
            global::Foam.IPlan<global::Foam.Unit> global::Foam.IStep<global::Foam.Unit>.Plan => Plan;
        }
    }
}

```

## Output · Foam.Composition.Prices.S.CheckMagnitude.g.cs

```csharp
// <auto-generated/>
#nullable enable
#nullable disable warnings
#pragma warning disable CS1591, CS0612, CS0618
namespace Prices
{
    public static partial class SExtensions
    {
        extension(global::Prices.S)
        {
            [global::Foam.StepFactoryAttribute]
            public static global::Prices.S.CheckMagnitude CheckMagnitude([global::Foam.EnsuresAttribute<global::Prices.Positive>] global::Prices.Magnitude amount)
                => new global::Prices.S.CheckMagnitude(amount);
        }
    }

    partial class S
    {
        [global::Foam.StepContractAttribute(typeof(global::Prices.NonPositive))]
        partial record CheckMagnitude : global::Foam.IStep<global::Foam.Unit, CheckMagnitude.Error>, global::Foam.ITypedStep<global::Foam.Unit, CheckMagnitude.Result>
        {
            [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
            [global::System.Runtime.CompilerServices.CompilerGenerated]
            public static implicit operator global::Foam.Result<global::Foam.Unit>(CheckMagnitude step) => global::Foam.Flow.Ok((global::Foam.IStep<global::Foam.Unit>)step);
            [global::System.Runtime.CompilerServices.Union]
            public readonly struct Error : Error.IUnionMembers
            {
                private readonly byte _tag;
                private readonly object? _reference;

                private Error(object? value, byte tag)
                {
                    _reference = value;
                    _tag = value is null ? (byte)0 : tag;
                }

                object? IUnionMembers.Value => _tag switch
                {
                    1 => _reference,
                    _ => null,
                };
                bool IUnionMembers.HasValue => _tag != 0;

                bool IUnionMembers.TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value)
                {
                    if (_reference is global::Prices.NonPositive reference)
                    {
                        value = reference;
                        return true;
                    }
                    value = default!;
                    return false;
                }

                public interface IUnionMembers
                {
                    object? Value { get; }
                    bool HasValue { get; }
                    bool TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value);

                    static Error Create(global::Prices.NonPositive value) => new(value, 1);
                }
            }
            public static global::Foam.StepReplacement Replace(global::System.Func<CheckMagnitude, global::Foam.StepContext, global::System.Threading.Tasks.ValueTask<Result>> replacement)
            {
                global::System.ArgumentNullException.ThrowIfNull(replacement);

                return new global::Foam.StepReplacement.For<CheckMagnitude, global::Foam.Unit>(
                    [global::System.Diagnostics.StackTraceHidden] async (step, context) => (await replacement(step, context).ConfigureAwait(false)).ToResult());
            }
            [global::System.Runtime.CompilerServices.Union]
            public readonly struct Result : Result.IUnionMembers, global::Foam.IStepResult<Result, global::Foam.Unit>
            {
                private readonly byte _tag;
                private readonly object? _reference;
                private readonly global::Foam.Unit _case1;

                private Result(object? value, byte tag)
                {
                    _reference = value;
                    _tag = value is null ? (byte)0 : tag;
                }
                private Result(global::Foam.Unit value)
                {
                    _case1 = value;
                    _tag = 1;
                }

                object IUnionMembers.Value => _tag switch
                {
                    1 => _case1,
                    2 => _reference,
                    _ => (object?)null,
                };
                bool IUnionMembers.HasValue => _tag != 0;

                bool IUnionMembers.TryGetValue(out global::Foam.Unit value)
                {
                    value = _tag == 1 ? _case1 : default!;
                    return _tag == 1;
                }

                bool IUnionMembers.TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value)
                {
                    if (_tag != 1 && _reference is global::Prices.NonPositive reference)
                    {
                        value = reference;
                        return true;
                    }
                    value = default!;
                    return false;
                }

                public bool IsOk => _tag == 1;
                public global::Foam.Unit Value => IsOk ? _case1 : throw new global::System.InvalidOperationException("The step failed. Read Error, or check IsOk first.");

                public bool TryGetValue(out global::Foam.Unit value)
                {
                    value = IsOk ? _case1 : default!;
                    return IsOk;
                }

                public global::Prices.S.CheckMagnitude.Error Error
                {
                    get
                    {
                        if (_tag == 2) return (global::Prices.NonPositive)_reference!;
                        return default;
                    }
                }

                public bool TryGetError(out global::Prices.S.CheckMagnitude.Error error)
                {
                    error = Error;
                    return _tag > 1;
                }

                public global::Foam.Result<global::Foam.Unit> ToResult() => _tag switch
                {
                    1 => global::Foam.Flow.Ok<global::Foam.Unit>(_case1),
                    2 => global::Foam.Flow.Error((global::Prices.NonPositive)_reference!),
                    _ => throw new global::System.InvalidOperationException("The replacement returned no outcome."),
                };

                public static Result From(global::Foam.Result<global::Foam.Unit> result)
                {
                    if (result.IsOk) return new Result(result.Value);
                    var failure = result.Error;
                    if (failure.Type == typeof(global::Prices.NonPositive)) return new Result((global::Prices.NonPositive)failure.Value, 2);
                    throw new global::System.InvalidOperationException($"Unexpected failure '{result.Error.Type}' in Prices.S.CheckMagnitude.");
                }

                public interface IUnionMembers
                {
                    object Value { get; }
                    bool HasValue { get; }
                    bool TryGetValue(out global::Foam.Unit value);
                    bool TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value);

                    static Result Create(global::Foam.Unit value) => new(value);
                    static Result Create(global::Prices.NonPositive value) => new(value, 2);
                }
            }
            public static global::Foam.Plan<global::Prices.S.CheckMagnitude, global::Foam.Unit> Plan => __FoamPlanHolder.Plan;
            global::Foam.IPlan<global::Foam.Unit> global::Foam.IStep<global::Foam.Unit>.Plan => Plan;
        }
    }
}

```

## Output · Foam.Leaf.Prices.S.Read.g.cs

```csharp
// <auto-generated/>
#nullable enable
#nullable disable warnings
#pragma warning disable CS1591, CS0612, CS0618
namespace Prices
{
    public static partial class SExtensions
    {
        extension(global::Prices.S)
        {
            [global::Foam.StepFactoryAttribute]
            public static global::Prices.S.Read Read([global::Foam.RequiresAttribute<global::Prices.Positive>] global::Prices.Cents amount)
                => new global::Prices.S.Read(amount);
        }
    }

    partial class S
    {
        [global::Foam.StepContractAttribute(IsSynchronous = true)]
        partial record Read : global::Foam.IStep<global::System.Int32, global::Foam.Never>, global::Foam.ITypedStep<global::System.Int32, Read.Result>
        {
            [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
            [global::System.Runtime.CompilerServices.CompilerGenerated]
            public static implicit operator global::Foam.Result<global::System.Int32>(Read step) => global::Foam.Flow.Ok((global::Foam.IStep<global::System.Int32>)step);
            [global::System.Diagnostics.StackTraceHidden]
            [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
            public global::System.Threading.Tasks.ValueTask<global::Foam.Result<global::System.Int32>> RunAsync(global::Foam.StepContext context)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                return new(Execute());
            }
            public static global::Foam.StepReplacement Replace(global::System.Func<Read, global::Foam.StepContext, global::System.Threading.Tasks.ValueTask<Result>> replacement)
            {
                global::System.ArgumentNullException.ThrowIfNull(replacement);

                return new global::Foam.StepReplacement.For<Read, global::System.Int32>(
                    [global::System.Diagnostics.StackTraceHidden] async (step, context) => (await replacement(step, context).ConfigureAwait(false)).ToResult());
            }
            [global::System.Runtime.CompilerServices.Union]
            public readonly struct Result : Result.IUnionMembers, global::Foam.IStepResult<Result, global::System.Int32>
            {
                private readonly byte _tag;
                private readonly global::System.Int32 _case1;

                private Result(global::System.Int32 value)
                {
                    _case1 = value;
                    _tag = 1;
                }

                object IUnionMembers.Value => _tag switch
                {
                    1 => _case1,
                    _ => (object?)null,
                };
                bool IUnionMembers.HasValue => _tag != 0;

                bool IUnionMembers.TryGetValue(out global::System.Int32 value)
                {
                    value = _tag == 1 ? _case1 : default!;
                    return _tag == 1;
                }

                public bool IsOk => _tag == 1;
                public global::System.Int32 Value => IsOk ? _case1 : throw new global::System.InvalidOperationException("The step failed. Read Error, or check IsOk first.");

                public bool TryGetValue(out global::System.Int32 value)
                {
                    value = IsOk ? _case1 : default!;
                    return IsOk;
                }

                public global::Foam.Result<global::System.Int32> ToResult() => _tag switch
                {
                    1 => global::Foam.Flow.Ok<global::System.Int32>(_case1),
                    _ => throw new global::System.InvalidOperationException("The replacement returned no outcome."),
                };

                public static Result From(global::Foam.Result<global::System.Int32> result)
                {
                    if (result.IsOk) return new Result(result.Value);
                    throw new global::System.InvalidOperationException($"Unexpected failure '{result.Error.Type}' in Prices.S.Read.");
                }

                public interface IUnionMembers
                {
                    object Value { get; }
                    bool HasValue { get; }
                    bool TryGetValue(out global::System.Int32 value);

                    static Result Create(global::System.Int32 value) => new(value);
                }
            }
            public static global::Foam.Plan<global::Prices.S.Read, global::System.Int32> Plan => __FoamPlanHolder.Plan;
            global::Foam.IPlan<global::System.Int32> global::Foam.IStep<global::System.Int32>.Plan => Plan;
            private static class __FoamPlanHolder
            {
                internal static readonly global::Foam.Plan<global::Prices.S.Read, global::System.Int32> Plan = new(
                    global::Foam.PlanNode.LeafAsync<global::Prices.S.Read, global::System.Int32>(
                        [global::System.Diagnostics.StackTraceHidden] static (ref global::Prices.S.Read owner, global::Foam.StepContext context) => owner.RunAsync(context),
                        contract: new() { InputConditions = [new("Amount", ["global::Prices.Positive"], [])] }, declaredErrors: [], location: new("Prices.cs", 43, 29), isSynchronous: true)) { IsRunByStepEntry = true, HasSynchronousEntry = true };
            }
        }
    }
}

```

## Output · Foam.Leaf.Prices.S.ReadAmount.g.cs

```csharp
// <auto-generated/>
#nullable enable
#nullable disable warnings
#pragma warning disable CS1591, CS0612, CS0618
namespace Prices
{
    public static partial class SExtensions
    {
        extension(global::Prices.S)
        {
            [global::Foam.StepFactoryAttribute]
            public static global::Prices.S.ReadAmount ReadAmount([global::Foam.RequiresAttribute<global::Prices.Positive>] global::Prices.IAmount amount)
                => new global::Prices.S.ReadAmount(amount);
        }
    }

    partial class S
    {
        [global::Foam.StepContractAttribute(IsSynchronous = true)]
        partial record ReadAmount : global::Foam.IStep<global::System.Int32, global::Foam.Never>, global::Foam.ITypedStep<global::System.Int32, ReadAmount.Result>
        {
            [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
            [global::System.Runtime.CompilerServices.CompilerGenerated]
            public static implicit operator global::Foam.Result<global::System.Int32>(ReadAmount step) => global::Foam.Flow.Ok((global::Foam.IStep<global::System.Int32>)step);
            [global::System.Diagnostics.StackTraceHidden]
            [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
            public global::System.Threading.Tasks.ValueTask<global::Foam.Result<global::System.Int32>> RunAsync(global::Foam.StepContext context)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                return new(Execute());
            }
            public static global::Foam.StepReplacement Replace(global::System.Func<ReadAmount, global::Foam.StepContext, global::System.Threading.Tasks.ValueTask<Result>> replacement)
            {
                global::System.ArgumentNullException.ThrowIfNull(replacement);

                return new global::Foam.StepReplacement.For<ReadAmount, global::System.Int32>(
                    [global::System.Diagnostics.StackTraceHidden] async (step, context) => (await replacement(step, context).ConfigureAwait(false)).ToResult());
            }
            [global::System.Runtime.CompilerServices.Union]
            public readonly struct Result : Result.IUnionMembers, global::Foam.IStepResult<Result, global::System.Int32>
            {
                private readonly byte _tag;
                private readonly global::System.Int32 _case1;

                private Result(global::System.Int32 value)
                {
                    _case1 = value;
                    _tag = 1;
                }

                object IUnionMembers.Value => _tag switch
                {
                    1 => _case1,
                    _ => (object?)null,
                };
                bool IUnionMembers.HasValue => _tag != 0;

                bool IUnionMembers.TryGetValue(out global::System.Int32 value)
                {
                    value = _tag == 1 ? _case1 : default!;
                    return _tag == 1;
                }

                public bool IsOk => _tag == 1;
                public global::System.Int32 Value => IsOk ? _case1 : throw new global::System.InvalidOperationException("The step failed. Read Error, or check IsOk first.");

                public bool TryGetValue(out global::System.Int32 value)
                {
                    value = IsOk ? _case1 : default!;
                    return IsOk;
                }

                public global::Foam.Result<global::System.Int32> ToResult() => _tag switch
                {
                    1 => global::Foam.Flow.Ok<global::System.Int32>(_case1),
                    _ => throw new global::System.InvalidOperationException("The replacement returned no outcome."),
                };

                public static Result From(global::Foam.Result<global::System.Int32> result)
                {
                    if (result.IsOk) return new Result(result.Value);
                    throw new global::System.InvalidOperationException($"Unexpected failure '{result.Error.Type}' in Prices.S.ReadAmount.");
                }

                public interface IUnionMembers
                {
                    object Value { get; }
                    bool HasValue { get; }
                    bool TryGetValue(out global::System.Int32 value);

                    static Result Create(global::System.Int32 value) => new(value);
                }
            }
            public static global::Foam.Plan<global::Prices.S.ReadAmount, global::System.Int32> Plan => __FoamPlanHolder.Plan;
            global::Foam.IPlan<global::System.Int32> global::Foam.IStep<global::System.Int32>.Plan => Plan;
            private static class __FoamPlanHolder
            {
                internal static readonly global::Foam.Plan<global::Prices.S.ReadAmount, global::System.Int32> Plan = new(
                    global::Foam.PlanNode.LeafAsync<global::Prices.S.ReadAmount, global::System.Int32>(
                        [global::System.Diagnostics.StackTraceHidden] static (ref global::Prices.S.ReadAmount owner, global::Foam.StepContext context) => owner.RunAsync(context),
                        contract: new() { InputConditions = [new("Amount", ["global::Prices.Positive"], [])] }, declaredErrors: [], location: new("Prices.cs", 51, 29), isSynchronous: true)) { IsRunByStepEntry = true, HasSynchronousEntry = true };
            }
        }
    }
}

```

## Output · Foam.Leaf.Prices.S.ReadWhole.g.cs

```csharp
// <auto-generated/>
#nullable enable
#nullable disable warnings
#pragma warning disable CS1591, CS0612, CS0618
namespace Prices
{
    public static partial class SExtensions
    {
        extension(global::Prices.S)
        {
            [global::Foam.StepFactoryAttribute]
            public static global::Prices.S.ReadWhole ReadWhole([global::Foam.RequiresAttribute<global::Prices.Positive>] global::Prices.Dollars amount)
                => new global::Prices.S.ReadWhole(amount);
        }
    }

    partial class S
    {
        [global::Foam.StepContractAttribute(IsSynchronous = true)]
        partial record ReadWhole : global::Foam.IStep<global::System.Int32, global::Foam.Never>, global::Foam.ITypedStep<global::System.Int32, ReadWhole.Result>
        {
            [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
            [global::System.Runtime.CompilerServices.CompilerGenerated]
            public static implicit operator global::Foam.Result<global::System.Int32>(ReadWhole step) => global::Foam.Flow.Ok((global::Foam.IStep<global::System.Int32>)step);
            [global::System.Diagnostics.StackTraceHidden]
            [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
            public global::System.Threading.Tasks.ValueTask<global::Foam.Result<global::System.Int32>> RunAsync(global::Foam.StepContext context)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                return new(Execute());
            }
            public static global::Foam.StepReplacement Replace(global::System.Func<ReadWhole, global::Foam.StepContext, global::System.Threading.Tasks.ValueTask<Result>> replacement)
            {
                global::System.ArgumentNullException.ThrowIfNull(replacement);

                return new global::Foam.StepReplacement.For<ReadWhole, global::System.Int32>(
                    [global::System.Diagnostics.StackTraceHidden] async (step, context) => (await replacement(step, context).ConfigureAwait(false)).ToResult());
            }
            [global::System.Runtime.CompilerServices.Union]
            public readonly struct Result : Result.IUnionMembers, global::Foam.IStepResult<Result, global::System.Int32>
            {
                private readonly byte _tag;
                private readonly global::System.Int32 _case1;

                private Result(global::System.Int32 value)
                {
                    _case1 = value;
                    _tag = 1;
                }

                object IUnionMembers.Value => _tag switch
                {
                    1 => _case1,
                    _ => (object?)null,
                };
                bool IUnionMembers.HasValue => _tag != 0;

                bool IUnionMembers.TryGetValue(out global::System.Int32 value)
                {
                    value = _tag == 1 ? _case1 : default!;
                    return _tag == 1;
                }

                public bool IsOk => _tag == 1;
                public global::System.Int32 Value => IsOk ? _case1 : throw new global::System.InvalidOperationException("The step failed. Read Error, or check IsOk first.");

                public bool TryGetValue(out global::System.Int32 value)
                {
                    value = IsOk ? _case1 : default!;
                    return IsOk;
                }

                public global::Foam.Result<global::System.Int32> ToResult() => _tag switch
                {
                    1 => global::Foam.Flow.Ok<global::System.Int32>(_case1),
                    _ => throw new global::System.InvalidOperationException("The replacement returned no outcome."),
                };

                public static Result From(global::Foam.Result<global::System.Int32> result)
                {
                    if (result.IsOk) return new Result(result.Value);
                    throw new global::System.InvalidOperationException($"Unexpected failure '{result.Error.Type}' in Prices.S.ReadWhole.");
                }

                public interface IUnionMembers
                {
                    object Value { get; }
                    bool HasValue { get; }
                    bool TryGetValue(out global::System.Int32 value);

                    static Result Create(global::System.Int32 value) => new(value);
                }
            }
            public static global::Foam.Plan<global::Prices.S.ReadWhole, global::System.Int32> Plan => __FoamPlanHolder.Plan;
            global::Foam.IPlan<global::System.Int32> global::Foam.IStep<global::System.Int32>.Plan => Plan;
            private static class __FoamPlanHolder
            {
                internal static readonly global::Foam.Plan<global::Prices.S.ReadWhole, global::System.Int32> Plan = new(
                    global::Foam.PlanNode.LeafAsync<global::Prices.S.ReadWhole, global::System.Int32>(
                        [global::System.Diagnostics.StackTraceHidden] static (ref global::Prices.S.ReadWhole owner, global::Foam.StepContext context) => owner.RunAsync(context),
                        contract: new() { InputConditions = [new("Amount", ["global::Prices.Positive"], [])] }, declaredErrors: [], location: new("Prices.cs", 47, 29), isSynchronous: true)) { IsRunByStepEntry = true, HasSynchronousEntry = true };
            }
        }
    }
}

```

## Output · Foam.PlanNodes.Billing.Constructor.0.g.cs

```csharp
// <auto-generated/>
#nullable enable annotations
#nullable disable warnings
#pragma warning disable CS1591, CS1998, CS8019, CS0612, CS0618
using Foam;
using Prices;
using static Foam.Flow;
using static Prices.SExtensions;
namespace Billing
{
partial record Constructor
{
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    [global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    public async global::System.Threading.Tasks.ValueTask<global::Foam.Result<global::System.Int32>> RunAsync(global::Foam.StepContext context)
    {
        #line hidden
        context.CancellationToken.ThrowIfCancellationRequested();
        var value = Execute_Call_Check();

        context.CancellationToken.ThrowIfCancellationRequested();
        #line 13 "Steps.cs"
        var checkResult = await context.CallAsync<global::Foam.Unit, global::Prices.S.Check>(value, typeof(Constructor), 1).ConfigureAwait(false);
        #line hidden
        if (!checkResult.IsOk)
        {
            return checkResult.Error;
        }

        context.CancellationToken.ThrowIfCancellationRequested();
        #line 13 "Steps.cs"
        var readWholeResult = await context.CallAsync<global::System.Int32, global::Prices.S.ReadWhole>(Execute_Call_ReadWhole(), typeof(Constructor), 1).ConfigureAwait(false);
        #line hidden
        if (!readWholeResult.IsOk)
        {
            return readWholeResult.Error;
        }
        var readWhole = readWholeResult.Value;

        return global::Foam.Flow.Ok<global::System.Int32>(readWhole);
        #line default
    }
    private static class __FoamPlanHolder
    {
        internal static readonly global::Foam.ParameterNode<global::Prices.S.Check> Variable___prepared = global::Foam.PlanNode.Parameter<global::Prices.S.Check>("__prepared", new global::Foam.SourceLocation("Steps.cs", 13, 37));
        internal static readonly global::Foam.ParameterNode<global::Foam.Unit> Variable__ = global::Foam.PlanNode.Parameter<global::Foam.Unit>("_", new global::Foam.SourceLocation("Steps.cs", 13, 37));
        internal static readonly global::Foam.Plan<Constructor, global::System.Int32> Plan = new(__FoamBuildNodes()) { IsRunByStepEntry = true };
    }
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    public static global::Foam.PlanNode<Constructor, global::System.Int32> __FoamSharedPlan => __FoamPlanHolder.Plan.Root;
    private static global::Foam.PlanNode<Constructor, global::System.Int32> __FoamBuildNodes()
    {
        var node0 = global::Foam.PlanNode.Ok<Constructor, global::Prices.S.Check>([global::System.Diagnostics.StackTraceHidden] static (ref Constructor self, global::Foam.Scope scope) => self.Execute_Call_Check(), new global::Foam.SourceLocation("Steps.cs", 13, 37));
        var node1 = global::Foam.PlanNode.Call<Constructor, global::Prices.S.Check, global::Foam.Unit>([global::System.Diagnostics.StackTraceHidden] static (ref Constructor self, global::Foam.Scope scope) => scope.Get(__FoamPlanHolder.Variable___prepared), static () => global::Prices.S.Check.__FoamSharedPlan, parametersRead: [__FoamPlanHolder.Variable___prepared], contract: new() { InputConditions = [new("Amount", [], ["global::Prices.Positive"])] }, declaredErrors: [typeof(global::Prices.NonPositive)], location: new global::Foam.SourceLocation("Steps.cs", 13, 37), call: 1);
        var node2 = global::Foam.PlanNode.CallAsync<Constructor, global::Prices.S.ReadWhole, global::System.Int32>([global::System.Diagnostics.StackTraceHidden] static (ref Constructor self, global::Foam.Scope scope) => self.Execute_Call_ReadWhole(), parametersRead: [], contract: new() { InputConditions = [new("Amount", ["global::Prices.Positive"], [])] }, declaredErrors: [], location: new global::Foam.SourceLocation("Steps.cs", 13, 67), call: 1, isSynchronous: true);
        var node3 = global::Foam.PlanNode.Then(node1, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable__, node2, new global::Foam.SourceLocation("Steps.cs", 13, 67)), new global::Foam.SourceLocation("Steps.cs", 13, 37));
        var node4 = global::Foam.PlanNode.Then(node0, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable___prepared, node3, new global::Foam.SourceLocation("Steps.cs", 13, 37)), new global::Foam.SourceLocation("Steps.cs", 13, 37));
        return node4.WithCompiledAsync([global::System.Diagnostics.StackTraceHidden] static (ref Constructor self, global::Foam.StepContext context) => self.RunAsync(context));
    }
    private global::Prices.S.Check Execute_Call_Check()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (13,37)-(13,55) 7 "Steps.cs"
return new S.Check(Amount);
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::Prices.S.ReadWhole Execute_Call_ReadWhole()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (13,67)-(13,98) 7 "Steps.cs"
return new S.ReadWhole((Dollars)Amount);
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
}
}

```

## Output · Foam.PlanNodes.Billing.Factory.0.g.cs

```csharp
// <auto-generated/>
#nullable enable annotations
#nullable disable warnings
#pragma warning disable CS1591, CS1998, CS8019, CS0612, CS0618
using Foam;
using Prices;
using static Foam.Flow;
using static Prices.SExtensions;
namespace Billing
{
partial record Factory
{
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    [global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    public async global::System.Threading.Tasks.ValueTask<global::Foam.Result<global::System.Int32>> RunAsync(global::Foam.StepContext context)
    {
        #line hidden
        context.CancellationToken.ThrowIfCancellationRequested();
        var value = Execute_Call_Check();

        context.CancellationToken.ThrowIfCancellationRequested();
        #line 8 "Steps.cs"
        var checkResult = await context.CallAsync<global::Foam.Unit, global::Prices.S.Check>(value, typeof(Factory), 1).ConfigureAwait(false);
        #line hidden
        if (!checkResult.IsOk)
        {
            return checkResult.Error;
        }

        context.CancellationToken.ThrowIfCancellationRequested();
        #line 8 "Steps.cs"
        var readWholeResult = await context.CallAsync<global::System.Int32, global::Prices.S.ReadWhole>(Execute_Call_ReadWhole(), typeof(Factory), 1).ConfigureAwait(false);
        #line hidden
        if (!readWholeResult.IsOk)
        {
            return readWholeResult.Error;
        }
        var readWhole = readWholeResult.Value;

        return global::Foam.Flow.Ok<global::System.Int32>(readWhole);
        #line default
    }
    private static class __FoamPlanHolder
    {
        internal static readonly global::Foam.ParameterNode<global::Prices.S.Check> Variable___prepared = global::Foam.PlanNode.Parameter<global::Prices.S.Check>("__prepared", new global::Foam.SourceLocation("Steps.cs", 8, 37));
        internal static readonly global::Foam.ParameterNode<global::Foam.Unit> Variable__ = global::Foam.PlanNode.Parameter<global::Foam.Unit>("_", new global::Foam.SourceLocation("Steps.cs", 8, 37));
        internal static readonly global::Foam.Plan<Factory, global::System.Int32> Plan = new(__FoamBuildNodes()) { IsRunByStepEntry = true };
    }
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    public static global::Foam.PlanNode<Factory, global::System.Int32> __FoamSharedPlan => __FoamPlanHolder.Plan.Root;
    private static global::Foam.PlanNode<Factory, global::System.Int32> __FoamBuildNodes()
    {
        var node0 = global::Foam.PlanNode.Ok<Factory, global::Prices.S.Check>([global::System.Diagnostics.StackTraceHidden] static (ref Factory self, global::Foam.Scope scope) => self.Execute_Call_Check(), new global::Foam.SourceLocation("Steps.cs", 8, 37));
        var node1 = global::Foam.PlanNode.Call<Factory, global::Prices.S.Check, global::Foam.Unit>([global::System.Diagnostics.StackTraceHidden] static (ref Factory self, global::Foam.Scope scope) => scope.Get(__FoamPlanHolder.Variable___prepared), static () => global::Prices.S.Check.__FoamSharedPlan, parametersRead: [__FoamPlanHolder.Variable___prepared], contract: new() { InputConditions = [new("Amount", [], ["global::Prices.Positive"])] }, declaredErrors: [typeof(global::Prices.NonPositive)], location: new global::Foam.SourceLocation("Steps.cs", 8, 37), call: 1);
        var node2 = global::Foam.PlanNode.CallAsync<Factory, global::Prices.S.ReadWhole, global::System.Int32>([global::System.Diagnostics.StackTraceHidden] static (ref Factory self, global::Foam.Scope scope) => self.Execute_Call_ReadWhole(), parametersRead: [], contract: new() { InputConditions = [new("Amount", ["global::Prices.Positive"], [])] }, declaredErrors: [], location: new global::Foam.SourceLocation("Steps.cs", 8, 61), call: 1, isSynchronous: true);
        var node3 = global::Foam.PlanNode.Then(node1, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable__, node2, new global::Foam.SourceLocation("Steps.cs", 8, 61)), new global::Foam.SourceLocation("Steps.cs", 8, 37));
        var node4 = global::Foam.PlanNode.Then(node0, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable___prepared, node3, new global::Foam.SourceLocation("Steps.cs", 8, 37)), new global::Foam.SourceLocation("Steps.cs", 8, 37));
        return node4.WithCompiledAsync([global::System.Diagnostics.StackTraceHidden] static (ref Factory self, global::Foam.StepContext context) => self.RunAsync(context));
    }
    private global::Prices.S.Check Execute_Call_Check()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (8,37)-(8,49) 7 "Steps.cs"
return Check(Amount);
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::Prices.S.ReadWhole Execute_Call_ReadWhole()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (8,61)-(8,78) 7 "Steps.cs"
return ReadWhole(Amount!);
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
}
}

```

## Output · Foam.PlanNodes.Billing.MapProjection.0.g.cs

```csharp
// <auto-generated/>
#nullable enable annotations
#nullable disable warnings
#pragma warning disable CS1591, CS1998, CS8019, CS0612, CS0618
using Foam;
using Prices;
using static Foam.Flow;
using static Prices.SExtensions;
namespace Billing
{
partial record MapProjection
{
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    [global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    public async global::System.Threading.Tasks.ValueTask<global::Foam.Result<global::System.Int32>> RunAsync(global::Foam.StepContext context)
    {
        #line hidden
        context.CancellationToken.ThrowIfCancellationRequested();
        var value = Execute_Ok_Cents();

        context.CancellationToken.ThrowIfCancellationRequested();
        #line 19 "Steps.cs"
        var checkResult = await context.CallAsync<global::Foam.Unit, global::Prices.S.Check>(Execute_Call_Check(value), typeof(MapProjection), 1).ConfigureAwait(false);
        #line hidden
        if (!checkResult.IsOk)
        {
            return checkResult.Error;
        }
        var value2 = Execute_Map_Dollars(value);

        context.CancellationToken.ThrowIfCancellationRequested();
        #line 20 "Steps.cs"
        var readWholeResult = await context.CallAsync<global::System.Int32, global::Prices.S.ReadWhole>(Execute_Call_ReadWhole(value2), typeof(MapProjection), 1).ConfigureAwait(false);
        #line hidden
        if (!readWholeResult.IsOk)
        {
            return readWholeResult.Error;
        }
        var readWhole = readWholeResult.Value;

        return global::Foam.Flow.Ok<global::System.Int32>(readWhole);
        #line default
    }
    private static class __FoamPlanHolder
    {
        internal static readonly global::Foam.ParameterNode<global::Prices.Cents> Variable___prepared = global::Foam.PlanNode.Parameter<global::Prices.Cents>("__prepared", new global::Foam.SourceLocation("Steps.cs", 19, 12));
        internal static readonly global::Foam.ParameterNode<global::Prices.Cents> Variable_value = global::Foam.PlanNode.Parameter<global::Prices.Cents>("value", new global::Foam.SourceLocation("Steps.cs", 19, 12));
        internal static readonly global::Foam.ParameterNode<global::Prices.Cents> Variable_value_ = global::Foam.PlanNode.Parameter<global::Prices.Cents>("value", new global::Foam.SourceLocation("Steps.cs", 19, 12));
        internal static readonly global::Foam.ParameterNode<global::Prices.Dollars> Variable_value__ = global::Foam.PlanNode.Parameter<global::Prices.Dollars>("value", new global::Foam.SourceLocation("Steps.cs", 19, 12));
        internal static readonly global::Foam.Plan<MapProjection, global::System.Int32> Plan = new(__FoamBuildNodes()) { IsRunByStepEntry = true };
    }
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    public static global::Foam.PlanNode<MapProjection, global::System.Int32> __FoamSharedPlan => __FoamPlanHolder.Plan.Root;
    private static global::Foam.PlanNode<MapProjection, global::System.Int32> __FoamBuildNodes()
    {
        var node0 = global::Foam.PlanNode.Ok<MapProjection, global::Prices.Cents>([global::System.Diagnostics.StackTraceHidden] static (ref MapProjection self, global::Foam.Scope scope) => self.Execute_Ok_Cents(), new global::Foam.SourceLocation("Steps.cs", 19, 12));
        var node1 = global::Foam.PlanNode.Ok<MapProjection, global::Prices.Cents>([global::System.Diagnostics.StackTraceHidden] static (ref MapProjection self, global::Foam.Scope scope) => scope.Get(__FoamPlanHolder.Variable___prepared), new global::Foam.SourceLocation("Steps.cs", 19, 12), parametersRead: [__FoamPlanHolder.Variable___prepared]);
        var node2 = global::Foam.PlanNode.Call<MapProjection, global::Prices.S.Check, global::Foam.Unit>([global::System.Diagnostics.StackTraceHidden] static (ref MapProjection self, global::Foam.Scope scope) => self.Execute_Call_Check(scope.Get(__FoamPlanHolder.Variable_value)), static () => global::Prices.S.Check.__FoamSharedPlan, parametersRead: [__FoamPlanHolder.Variable_value], contract: new() { InputConditions = [new("Amount", [], ["global::Prices.Positive"])] }, declaredErrors: [typeof(global::Prices.NonPositive)], location: new global::Foam.SourceLocation("Steps.cs", 19, 35), call: 1);
        var node3 = global::Foam.PlanNode.Do(node1, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable_value, node2, new global::Foam.SourceLocation("Steps.cs", 19, 35)), new global::Foam.SourceLocation("Steps.cs", 19, 12));
        var node4 = global::Foam.PlanNode.Ok<MapProjection, global::Prices.Dollars>([global::System.Diagnostics.StackTraceHidden] static (ref MapProjection self, global::Foam.Scope scope) => self.Execute_Map_Dollars(scope.Get(__FoamPlanHolder.Variable_value_)), new global::Foam.SourceLocation("Steps.cs", 20, 43), parametersRead: [__FoamPlanHolder.Variable_value_]);
        var node5 = global::Foam.PlanNode.Map(node3, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable_value_, node4, new global::Foam.SourceLocation("Steps.cs", 20, 43)), new global::Foam.SourceLocation("Steps.cs", 19, 12));
        var node6 = global::Foam.PlanNode.CallAsync<MapProjection, global::Prices.S.ReadWhole, global::System.Int32>([global::System.Diagnostics.StackTraceHidden] static (ref MapProjection self, global::Foam.Scope scope) => self.Execute_Call_ReadWhole(scope.Get(__FoamPlanHolder.Variable_value__)), parametersRead: [__FoamPlanHolder.Variable_value__], contract: new() { InputConditions = [new("Amount", ["global::Prices.Positive"], [])] }, declaredErrors: [], location: new global::Foam.SourceLocation("Steps.cs", 20, 65), call: 1, isSynchronous: true);
        var node7 = global::Foam.PlanNode.Then(node5, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable_value__, node6, new global::Foam.SourceLocation("Steps.cs", 20, 65)), new global::Foam.SourceLocation("Steps.cs", 19, 12));
        var node8 = global::Foam.PlanNode.Then(node0, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable___prepared, node7, new global::Foam.SourceLocation("Steps.cs", 19, 12)), new global::Foam.SourceLocation("Steps.cs", 19, 12));
        return node8.WithCompiledAsync([global::System.Diagnostics.StackTraceHidden] static (ref MapProjection self, global::Foam.StepContext context) => self.RunAsync(context));
    }
    private global::Prices.Cents Execute_Ok_Cents()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (19,15)-(19,20) 9 "Steps.cs"
return ((Amount))!;
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::Prices.S.Check Execute_Call_Check(global::Prices.Cents value)
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (19,35)-(19,46) 7 "Steps.cs"
return Check(value);
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::Prices.Dollars Execute_Map_Dollars(global::Prices.Cents value)
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (20,43)-(20,48) 7 "Steps.cs"
return value!;
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::Prices.S.ReadWhole Execute_Call_ReadWhole(global::Prices.Dollars value)
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (20,65)-(20,80) 7 "Steps.cs"
return ReadWhole(value);
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
}
}

```

## Output · Foam.PlanNodes.Billing.OkPayload.0.g.cs

```csharp
// <auto-generated/>
#nullable enable annotations
#nullable disable warnings
#pragma warning disable CS1591, CS1998, CS8019, CS0612, CS0618
using Foam;
using Prices;
using static Foam.Flow;
using static Prices.SExtensions;
namespace Billing
{
partial record OkPayload
{
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    [global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    public async global::System.Threading.Tasks.ValueTask<global::Foam.Result<global::System.Int32>> RunAsync(global::Foam.StepContext context)
    {
        #line hidden
        context.CancellationToken.ThrowIfCancellationRequested();
        var value = Execute_Call_Check();

        context.CancellationToken.ThrowIfCancellationRequested();
        #line 26 "Steps.cs"
        var checkResult = await context.CallAsync<global::Foam.Unit, global::Prices.S.Check>(value, typeof(OkPayload), 1).ConfigureAwait(false);
        #line hidden
        if (!checkResult.IsOk)
        {
            return checkResult.Error;
        }

        context.CancellationToken.ThrowIfCancellationRequested();
        var value2 = Execute_Ok_Dollars();

        context.CancellationToken.ThrowIfCancellationRequested();
        #line 26 "Steps.cs"
        var readWholeResult = await context.CallAsync<global::System.Int32, global::Prices.S.ReadWhole>(Execute_Call_ReadWhole(value2), typeof(OkPayload), 1).ConfigureAwait(false);
        #line hidden
        if (!readWholeResult.IsOk)
        {
            return readWholeResult.Error;
        }
        var readWhole = readWholeResult.Value;

        return global::Foam.Flow.Ok<global::System.Int32>(readWhole);
        #line default
    }
    private static class __FoamPlanHolder
    {
        internal static readonly global::Foam.ParameterNode<global::Prices.S.Check> Variable___prepared = global::Foam.PlanNode.Parameter<global::Prices.S.Check>("__prepared", new global::Foam.SourceLocation("Steps.cs", 26, 12));
        internal static readonly global::Foam.ParameterNode<global::Foam.Unit> Variable__ = global::Foam.PlanNode.Parameter<global::Foam.Unit>("_", new global::Foam.SourceLocation("Steps.cs", 26, 12));
        internal static readonly global::Foam.ParameterNode<global::Prices.Dollars> Variable_value = global::Foam.PlanNode.Parameter<global::Prices.Dollars>("value", new global::Foam.SourceLocation("Steps.cs", 26, 12));
        internal static readonly global::Foam.Plan<OkPayload, global::System.Int32> Plan = new(__FoamBuildNodes()) { IsRunByStepEntry = true };
    }
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    public static global::Foam.PlanNode<OkPayload, global::System.Int32> __FoamSharedPlan => __FoamPlanHolder.Plan.Root;
    private static global::Foam.PlanNode<OkPayload, global::System.Int32> __FoamBuildNodes()
    {
        var node0 = global::Foam.PlanNode.Ok<OkPayload, global::Prices.S.Check>([global::System.Diagnostics.StackTraceHidden] static (ref OkPayload self, global::Foam.Scope scope) => self.Execute_Call_Check(), new global::Foam.SourceLocation("Steps.cs", 26, 12));
        var node1 = global::Foam.PlanNode.Call<OkPayload, global::Prices.S.Check, global::Foam.Unit>([global::System.Diagnostics.StackTraceHidden] static (ref OkPayload self, global::Foam.Scope scope) => scope.Get(__FoamPlanHolder.Variable___prepared), static () => global::Prices.S.Check.__FoamSharedPlan, parametersRead: [__FoamPlanHolder.Variable___prepared], contract: new() { InputConditions = [new("Amount", [], ["global::Prices.Positive"])] }, declaredErrors: [typeof(global::Prices.NonPositive)], location: new global::Foam.SourceLocation("Steps.cs", 26, 12), call: 1);
        var node2 = global::Foam.PlanNode.Ok<OkPayload, global::Prices.Dollars>([global::System.Diagnostics.StackTraceHidden] static (ref OkPayload self, global::Foam.Scope scope) => self.Execute_Ok_Dollars(), new global::Foam.SourceLocation("Steps.cs", 26, 36));
        var node3 = global::Foam.PlanNode.Then(node1, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable__, node2, new global::Foam.SourceLocation("Steps.cs", 26, 36)), new global::Foam.SourceLocation("Steps.cs", 26, 12));
        var node4 = global::Foam.PlanNode.CallAsync<OkPayload, global::Prices.S.ReadWhole, global::System.Int32>([global::System.Diagnostics.StackTraceHidden] static (ref OkPayload self, global::Foam.Scope scope) => self.Execute_Call_ReadWhole(scope.Get(__FoamPlanHolder.Variable_value)), parametersRead: [__FoamPlanHolder.Variable_value], contract: new() { InputConditions = [new("Amount", ["global::Prices.Positive"], [])] }, declaredErrors: [], location: new global::Foam.SourceLocation("Steps.cs", 26, 71), call: 1, isSynchronous: true);
        var node5 = global::Foam.PlanNode.Then(node3, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable_value, node4, new global::Foam.SourceLocation("Steps.cs", 26, 71)), new global::Foam.SourceLocation("Steps.cs", 26, 12));
        var node6 = global::Foam.PlanNode.Then(node0, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable___prepared, node5, new global::Foam.SourceLocation("Steps.cs", 26, 12)), new global::Foam.SourceLocation("Steps.cs", 26, 12));
        return node6.WithCompiledAsync([global::System.Diagnostics.StackTraceHidden] static (ref OkPayload self, global::Foam.StepContext context) => self.RunAsync(context));
    }
    private global::Prices.S.Check Execute_Call_Check()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (26,12)-(26,24) 7 "Steps.cs"
return Check(Amount);
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::Prices.Dollars Execute_Ok_Dollars()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (26,48)-(26,53) 9 "Steps.cs"
return ((Amount))!;
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::Prices.S.ReadWhole Execute_Call_ReadWhole(global::Prices.Dollars value)
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (26,71)-(26,86) 7 "Steps.cs"
return ReadWhole(value);
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
}
}

```

## Output · Foam.PlanNodes.Billing.QueryPredicate.0.g.cs

```csharp
// <auto-generated/>
#nullable enable annotations
#nullable disable warnings
#pragma warning disable CS1591, CS1998, CS8019, CS0612, CS0618
using Foam;
using Prices;
using static Foam.Flow;
using static Prices.SExtensions;
namespace Billing
{
partial record QueryPredicate
{
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    [global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    public async global::System.Threading.Tasks.ValueTask<global::Foam.Result<global::System.Int32>> RunAsync(global::Foam.StepContext context)
    {
        #line hidden
        context.CancellationToken.ThrowIfCancellationRequested();
        var value = Execute_Ok_Cents();

        context.CancellationToken.ThrowIfCancellationRequested();
        #line 33 "Steps.cs"
        var checkMagnitudeResult = await context.CallAsync<global::Foam.Unit, global::Prices.S.CheckMagnitude>(Execute_Call_CheckMagnitude(value), typeof(QueryPredicate), 1).ConfigureAwait(false);
        #line hidden
        if (!checkMagnitudeResult.IsOk)
        {
            return checkMagnitudeResult.Error;
        }

        context.CancellationToken.ThrowIfCancellationRequested();
        #line 34 "Steps.cs"
        var resultResult = await context.CallAsync<global::System.Int32, global::Prices.S.Read>(Execute_Call_Read(value), typeof(QueryPredicate), 1).ConfigureAwait(false);
        #line hidden
        if (!resultResult.IsOk)
        {
            return resultResult.Error;
        }
        var result = resultResult.Value;

        return global::Foam.Flow.Ok<global::System.Int32>(result);
        #line default
    }
    private static class __FoamPlanHolder
    {
        internal static readonly global::Foam.ParameterNode<global::Prices.Cents> Variable_value = global::Foam.PlanNode.Parameter<global::Prices.Cents>("value", new global::Foam.SourceLocation("Steps.cs", 32, 12));
        internal static readonly global::Foam.ParameterNode<global::System.Int32> Variable_result = global::Foam.PlanNode.Parameter<global::System.Int32>("result", new global::Foam.SourceLocation("Steps.cs", 34, 12));
        internal static readonly global::Foam.Plan<QueryPredicate, global::System.Int32> Plan = new(__FoamBuildNodes()) { IsRunByStepEntry = true };
    }
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    public static global::Foam.PlanNode<QueryPredicate, global::System.Int32> __FoamSharedPlan => __FoamPlanHolder.Plan.Root;
    private static global::Foam.PlanNode<QueryPredicate, global::System.Int32> __FoamBuildNodes()
    {
        var node0 = global::Foam.PlanNode.Ok<QueryPredicate, global::Prices.Cents>([global::System.Diagnostics.StackTraceHidden] static (ref QueryPredicate self, global::Foam.Scope scope) => self.Execute_Ok_Cents(), new global::Foam.SourceLocation("Steps.cs", 32, 26));
        var node1 = global::Foam.PlanNode.Call<QueryPredicate, global::Prices.S.CheckMagnitude, global::Foam.Unit>([global::System.Diagnostics.StackTraceHidden] static (ref QueryPredicate self, global::Foam.Scope scope) => self.Execute_Call_CheckMagnitude(scope.Get(__FoamPlanHolder.Variable_value)), static () => global::Prices.S.CheckMagnitude.__FoamSharedPlan, parametersRead: [__FoamPlanHolder.Variable_value], contract: new() { InputConditions = [new("Amount", [], ["global::Prices.Positive"])] }, declaredErrors: [typeof(global::Prices.NonPositive)], location: new global::Foam.SourceLocation("Steps.cs", 33, 18), call: 1);
        var node2 = global::Foam.PlanNode.Do(node0, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable_value, node1, new global::Foam.SourceLocation("Steps.cs", 33, 12)), new global::Foam.SourceLocation("Steps.cs", 33, 12));
        var node3 = global::Foam.PlanNode.CallAsync<QueryPredicate, global::Prices.S.Read, global::System.Int32>([global::System.Diagnostics.StackTraceHidden] static (ref QueryPredicate self, global::Foam.Scope scope) => self.Execute_Call_Read(scope.Get(__FoamPlanHolder.Variable_value)), parametersRead: [__FoamPlanHolder.Variable_value], contract: new() { InputConditions = [new("Amount", ["global::Prices.Positive"], [])] }, declaredErrors: [], location: new global::Foam.SourceLocation("Steps.cs", 34, 27), call: 1, isSynchronous: true);
        var node4 = global::Foam.PlanNode.Ok<QueryPredicate, global::System.Int32>([global::System.Diagnostics.StackTraceHidden] static (ref QueryPredicate self, global::Foam.Scope scope) => scope.Get(__FoamPlanHolder.Variable_result), new global::Foam.SourceLocation("Steps.cs", 35, 12), parametersRead: [__FoamPlanHolder.Variable_result]);
        var node5 = global::Foam.PlanNode.Map(node3, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable_result, node4, new global::Foam.SourceLocation("Steps.cs", 35, 12)), new global::Foam.SourceLocation("Steps.cs", 32, 12));
        var node6 = global::Foam.PlanNode.Then(node2, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable_value, node5, new global::Foam.SourceLocation("Steps.cs", 34, 12)), new global::Foam.SourceLocation("Steps.cs", 34, 12));
        return node6.WithCompiledAsync([global::System.Diagnostics.StackTraceHidden] static (ref QueryPredicate self, global::Foam.StepContext context) => self.RunAsync(context));
    }
    private global::Prices.Cents Execute_Ok_Cents()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (32,29)-(32,34) 9 "Steps.cs"
return ((Amount))!;
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::Prices.S.CheckMagnitude Execute_Call_CheckMagnitude(global::Prices.Cents value)
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (33,18)-(33,38) 7 "Steps.cs"
return CheckMagnitude(value);
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::Prices.S.Read Execute_Call_Read(global::Prices.Cents value)
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (34,27)-(34,37) 7 "Steps.cs"
return Read(value);
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
}
}

```

## Output · Foam.PlanNodes.Prices.S.Check.0.g.cs

```csharp
// <auto-generated/>
#nullable enable annotations
#nullable disable warnings
#pragma warning disable CS1591, CS1998, CS8019, CS0612, CS0618
using Foam;
using static Foam.Flow;
namespace Prices
{
partial class S
{
    partial record Check
    {
        [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
        [global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public async global::System.Threading.Tasks.ValueTask<global::Foam.Result<global::Foam.Unit>> RunAsync(global::Foam.StepContext context)
        {
            #line hidden
            context.CancellationToken.ThrowIfCancellationRequested();
            var condition = Execute_Condition_Unit();
            global::Foam.Unit value;
            if (condition)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                value = default(global::Foam.Unit);
            }
            else
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                return Execute_Fail_NonPositive();
            }

            return global::Foam.Flow.Ok<global::Foam.Unit>(value);
            #line default
        }
        private const string __FoamCountedAnswers = "33 18 33 18 44 6 global::Prices.Positive";
        private static class __FoamPlanHolder
        {
            internal static readonly global::Foam.Plan<Check, global::Foam.Unit> Plan = new(__FoamBuildNodes()) { IsRunByStepEntry = true };
        }
        [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
        public static global::Foam.PlanNode<Check, global::Foam.Unit> __FoamSharedPlan => __FoamPlanHolder.Plan.Root;
        private static global::Foam.PlanNode<Check, global::Foam.Unit> __FoamBuildNodes()
        {
            var node0 = global::Foam.PlanNode.Ok<Check, bool>([global::System.Diagnostics.StackTraceHidden] static (ref Check self, global::Foam.Scope scope) => self.Execute_Condition_Unit(), new global::Foam.SourceLocation("Prices.cs", 27, 42));
            var node1 = global::Foam.PlanNode.Ok<Check, global::Foam.Unit>(default(global::Foam.Unit), new global::Foam.SourceLocation("Prices.cs", 27, 63));
            var node2 = global::Foam.PlanNode.Fail<Check, global::Foam.Unit>([global::System.Diagnostics.StackTraceHidden] static (ref Check self, global::Foam.Scope scope) => self.Execute_Fail_NonPositive(), new global::Foam.SourceLocation("Prices.cs", 27, 70));
            var node3 = global::Foam.PlanNode.Conditional(node0, node1, node2, new global::Foam.SourceLocation("Prices.cs", 27, 42));
            return node3.WithCompiledAsync([global::System.Diagnostics.StackTraceHidden] static (ref Check self, global::Foam.StepContext context) => self.RunAsync(context));
        }
        private bool Execute_Condition_Unit()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (27,42)-(27,59) 7 "Prices.cs"
return IsPositive(Amount);
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
        private static global::Prices.NonPositive __FoamErrorType_Failure_1()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (27,70)-(27,93) 7 "Prices.cs"
return default!;
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
        private global::Foam.Failure Execute_Fail_NonPositive()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (27,70)-(27,93) 7 "Prices.cs"
return Error(new NonPositive());
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    }
}
}

```

## Output · Foam.PlanNodes.Prices.S.CheckMagnitude.0.g.cs

```csharp
// <auto-generated/>
#nullable enable annotations
#nullable disable warnings
#pragma warning disable CS1591, CS1998, CS8019, CS0612, CS0618
using Foam;
using static Foam.Flow;
namespace Prices
{
partial class S
{
    partial record CheckMagnitude
    {
        [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
        [global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public async global::System.Threading.Tasks.ValueTask<global::Foam.Result<global::Foam.Unit>> RunAsync(global::Foam.StepContext context)
        {
            #line hidden
            context.CancellationToken.ThrowIfCancellationRequested();
            var condition = Execute_Condition_Unit();
            global::Foam.Unit value;
            if (condition)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                value = default(global::Foam.Unit);
            }
            else
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                return Execute_Fail_NonPositive();
            }

            return global::Foam.Flow.Ok<global::Foam.Unit>(value);
            #line default
        }
        private const string __FoamCountedAnswers = "33 18 33 18 44 6 global::Prices.Positive";
        private static class __FoamPlanHolder
        {
            internal static readonly global::Foam.Plan<CheckMagnitude, global::Foam.Unit> Plan = new(__FoamBuildNodes()) { IsRunByStepEntry = true };
        }
        [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
        public static global::Foam.PlanNode<CheckMagnitude, global::Foam.Unit> __FoamSharedPlan => __FoamPlanHolder.Plan.Root;
        private static global::Foam.PlanNode<CheckMagnitude, global::Foam.Unit> __FoamBuildNodes()
        {
            var node0 = global::Foam.PlanNode.Ok<CheckMagnitude, bool>([global::System.Diagnostics.StackTraceHidden] static (ref CheckMagnitude self, global::Foam.Scope scope) => self.Execute_Condition_Unit(), new global::Foam.SourceLocation("Prices.cs", 39, 42));
            var node1 = global::Foam.PlanNode.Ok<CheckMagnitude, global::Foam.Unit>(default(global::Foam.Unit), new global::Foam.SourceLocation("Prices.cs", 39, 63));
            var node2 = global::Foam.PlanNode.Fail<CheckMagnitude, global::Foam.Unit>([global::System.Diagnostics.StackTraceHidden] static (ref CheckMagnitude self, global::Foam.Scope scope) => self.Execute_Fail_NonPositive(), new global::Foam.SourceLocation("Prices.cs", 39, 70));
            var node3 = global::Foam.PlanNode.Conditional(node0, node1, node2, new global::Foam.SourceLocation("Prices.cs", 39, 42));
            return node3.WithCompiledAsync([global::System.Diagnostics.StackTraceHidden] static (ref CheckMagnitude self, global::Foam.StepContext context) => self.RunAsync(context));
        }
        private bool Execute_Condition_Unit()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (39,42)-(39,59) 7 "Prices.cs"
return IsPositive(Amount);
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
        private static global::Prices.NonPositive __FoamErrorType_Failure_1()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (39,70)-(39,93) 7 "Prices.cs"
return default!;
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
        private global::Foam.Failure Execute_Fail_NonPositive()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (39,70)-(39,93) 7 "Prices.cs"
return Error(new NonPositive());
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    }
}
}

```

## Output · Foam.PlanNodes.Prices.S.CheckWhole.0.g.cs

```csharp
// <auto-generated/>
#nullable enable annotations
#nullable disable warnings
#pragma warning disable CS1591, CS1998, CS8019, CS0612, CS0618
using Foam;
using static Foam.Flow;
namespace Prices
{
partial class S
{
    partial record CheckWhole
    {
        [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
        [global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public async global::System.Threading.Tasks.ValueTask<global::Foam.Result<global::Foam.Unit>> RunAsync(global::Foam.StepContext context)
        {
            #line hidden
            context.CancellationToken.ThrowIfCancellationRequested();
            var condition = Execute_Condition_Unit();
            global::Foam.Unit value;
            if (condition)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                value = default(global::Foam.Unit);
            }
            else
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                return Execute_Fail_NonPositive();
            }

            return global::Foam.Flow.Ok<global::Foam.Unit>(value);
            #line default
        }
        private const string __FoamCountedAnswers = "33 18 33 18 44 6 global::Prices.Positive";
        private static class __FoamPlanHolder
        {
            internal static readonly global::Foam.Plan<CheckWhole, global::Foam.Unit> Plan = new(__FoamBuildNodes()) { IsRunByStepEntry = true };
        }
        [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
        public static global::Foam.PlanNode<CheckWhole, global::Foam.Unit> __FoamSharedPlan => __FoamPlanHolder.Plan.Root;
        private static global::Foam.PlanNode<CheckWhole, global::Foam.Unit> __FoamBuildNodes()
        {
            var node0 = global::Foam.PlanNode.Ok<CheckWhole, bool>([global::System.Diagnostics.StackTraceHidden] static (ref CheckWhole self, global::Foam.Scope scope) => self.Execute_Condition_Unit(), new global::Foam.SourceLocation("Prices.cs", 33, 42));
            var node1 = global::Foam.PlanNode.Ok<CheckWhole, global::Foam.Unit>(default(global::Foam.Unit), new global::Foam.SourceLocation("Prices.cs", 33, 63));
            var node2 = global::Foam.PlanNode.Fail<CheckWhole, global::Foam.Unit>([global::System.Diagnostics.StackTraceHidden] static (ref CheckWhole self, global::Foam.Scope scope) => self.Execute_Fail_NonPositive(), new global::Foam.SourceLocation("Prices.cs", 33, 70));
            var node3 = global::Foam.PlanNode.Conditional(node0, node1, node2, new global::Foam.SourceLocation("Prices.cs", 33, 42));
            return node3.WithCompiledAsync([global::System.Diagnostics.StackTraceHidden] static (ref CheckWhole self, global::Foam.StepContext context) => self.RunAsync(context));
        }
        private bool Execute_Condition_Unit()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (33,42)-(33,59) 7 "Prices.cs"
return IsPositive(Amount);
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
        private static global::Prices.NonPositive __FoamErrorType_Failure_1()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (33,70)-(33,93) 7 "Prices.cs"
return default!;
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
        private global::Foam.Failure Execute_Fail_NonPositive()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (33,70)-(33,93) 7 "Prices.cs"
return Error(new NonPositive());
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    }
}
}

```

## Output · Foam.Root.Billing.Constructor.g.cs

```csharp
// <auto-generated/>
#nullable enable
#nullable disable warnings
#pragma warning disable CS1591, CS0612, CS0618
namespace Billing
{
    public static partial class Steps
    {
        [global::Foam.StepFactoryAttribute]
        public static Constructor Constructor([global::Foam.EnsuresAttribute<global::Prices.Positive>] global::Prices.Cents amount)
            => new Constructor(amount);
    }

    [global::Foam.StepContractAttribute(typeof(global::Prices.NonPositive))]
    partial record Constructor : global::Foam.IStep<global::System.Int32, Constructor.Error>, global::Foam.ITypedStep<global::System.Int32, Constructor.Result>
    {
        [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
        [global::System.Runtime.CompilerServices.CompilerGenerated]
        public static implicit operator global::Foam.Result<global::System.Int32>(Constructor step) => global::Foam.Flow.Ok((global::Foam.IStep<global::System.Int32>)step);
        [global::System.Runtime.CompilerServices.Union]
        public readonly struct Error : Error.IUnionMembers
        {
            private readonly byte _tag;
            private readonly object? _reference;

            private Error(object? value, byte tag)
            {
                _reference = value;
                _tag = value is null ? (byte)0 : tag;
            }

            object? IUnionMembers.Value => _tag switch
            {
                1 => _reference,
                _ => null,
            };
            bool IUnionMembers.HasValue => _tag != 0;

            bool IUnionMembers.TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value)
            {
                if (_reference is global::Prices.NonPositive reference)
                {
                    value = reference;
                    return true;
                }
                value = default!;
                return false;
            }

            public interface IUnionMembers
            {
                object? Value { get; }
                bool HasValue { get; }
                bool TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value);

                static Error Create(global::Prices.NonPositive value) => new(value, 1);
            }
        }
        public static global::Foam.StepReplacement Replace(global::System.Func<Constructor, global::Foam.StepContext, global::System.Threading.Tasks.ValueTask<Result>> replacement)
        {
            global::System.ArgumentNullException.ThrowIfNull(replacement);

            return new global::Foam.StepReplacement.For<Constructor, global::System.Int32>(
                [global::System.Diagnostics.StackTraceHidden] async (step, context) => (await replacement(step, context).ConfigureAwait(false)).ToResult());
        }
        [global::System.Runtime.CompilerServices.Union]
        public readonly struct Result : Result.IUnionMembers, global::Foam.IStepResult<Result, global::System.Int32>
        {
            private readonly byte _tag;
            private readonly object? _reference;
            private readonly global::System.Int32 _case1;

            private Result(object? value, byte tag)
            {
                _reference = value;
                _tag = value is null ? (byte)0 : tag;
            }
            private Result(global::System.Int32 value)
            {
                _case1 = value;
                _tag = 1;
            }

            object IUnionMembers.Value => _tag switch
            {
                1 => _case1,
                2 => _reference,
                _ => (object?)null,
            };
            bool IUnionMembers.HasValue => _tag != 0;

            bool IUnionMembers.TryGetValue(out global::System.Int32 value)
            {
                value = _tag == 1 ? _case1 : default!;
                return _tag == 1;
            }

            bool IUnionMembers.TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value)
            {
                if (_tag != 1 && _reference is global::Prices.NonPositive reference)
                {
                    value = reference;
                    return true;
                }
                value = default!;
                return false;
            }

            public bool IsOk => _tag == 1;
            public global::System.Int32 Value => IsOk ? _case1 : throw new global::System.InvalidOperationException("The step failed. Read Error, or check IsOk first.");

            public bool TryGetValue(out global::System.Int32 value)
            {
                value = IsOk ? _case1 : default!;
                return IsOk;
            }

            public global::Billing.Constructor.Error Error
            {
                get
                {
                    if (_tag == 2) return (global::Prices.NonPositive)_reference!;
                    return default;
                }
            }

            public bool TryGetError(out global::Billing.Constructor.Error error)
            {
                error = Error;
                return _tag > 1;
            }

            public global::Foam.Result<global::System.Int32> ToResult() => _tag switch
            {
                1 => global::Foam.Flow.Ok<global::System.Int32>(_case1),
                2 => global::Foam.Flow.Error((global::Prices.NonPositive)_reference!),
                _ => throw new global::System.InvalidOperationException("The replacement returned no outcome."),
            };

            public static Result From(global::Foam.Result<global::System.Int32> result)
            {
                if (result.IsOk) return new Result(result.Value);
                var failure = result.Error;
                if (failure.Type == typeof(global::Prices.NonPositive)) return new Result((global::Prices.NonPositive)failure.Value, 2);
                throw new global::System.InvalidOperationException($"Unexpected failure '{result.Error.Type}' in Billing.Constructor.");
            }

            public interface IUnionMembers
            {
                object Value { get; }
                bool HasValue { get; }
                bool TryGetValue(out global::System.Int32 value);
                bool TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value);

                static Result Create(global::System.Int32 value) => new(value);
                static Result Create(global::Prices.NonPositive value) => new(value, 2);
            }
        }
        public static global::Foam.Plan<global::Billing.Constructor, global::System.Int32> Plan => __FoamPlanHolder.Plan;
        global::Foam.IPlan<global::System.Int32> global::Foam.IStep<global::System.Int32>.Plan => Plan;
    }
}

```

## Output · Foam.Root.Billing.Factory.g.cs

```csharp
// <auto-generated/>
#nullable enable
#nullable disable warnings
#pragma warning disable CS1591, CS0612, CS0618
namespace Billing
{
    public static partial class Steps
    {
        [global::Foam.StepFactoryAttribute]
        public static Factory Factory([global::Foam.EnsuresAttribute<global::Prices.Positive>] global::Prices.Cents amount)
            => new Factory(amount);
    }

    [global::Foam.StepContractAttribute(typeof(global::Prices.NonPositive))]
    partial record Factory : global::Foam.IStep<global::System.Int32, Factory.Error>, global::Foam.ITypedStep<global::System.Int32, Factory.Result>
    {
        [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
        [global::System.Runtime.CompilerServices.CompilerGenerated]
        public static implicit operator global::Foam.Result<global::System.Int32>(Factory step) => global::Foam.Flow.Ok((global::Foam.IStep<global::System.Int32>)step);
        [global::System.Runtime.CompilerServices.Union]
        public readonly struct Error : Error.IUnionMembers
        {
            private readonly byte _tag;
            private readonly object? _reference;

            private Error(object? value, byte tag)
            {
                _reference = value;
                _tag = value is null ? (byte)0 : tag;
            }

            object? IUnionMembers.Value => _tag switch
            {
                1 => _reference,
                _ => null,
            };
            bool IUnionMembers.HasValue => _tag != 0;

            bool IUnionMembers.TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value)
            {
                if (_reference is global::Prices.NonPositive reference)
                {
                    value = reference;
                    return true;
                }
                value = default!;
                return false;
            }

            public interface IUnionMembers
            {
                object? Value { get; }
                bool HasValue { get; }
                bool TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value);

                static Error Create(global::Prices.NonPositive value) => new(value, 1);
            }
        }
        public static global::Foam.StepReplacement Replace(global::System.Func<Factory, global::Foam.StepContext, global::System.Threading.Tasks.ValueTask<Result>> replacement)
        {
            global::System.ArgumentNullException.ThrowIfNull(replacement);

            return new global::Foam.StepReplacement.For<Factory, global::System.Int32>(
                [global::System.Diagnostics.StackTraceHidden] async (step, context) => (await replacement(step, context).ConfigureAwait(false)).ToResult());
        }
        [global::System.Runtime.CompilerServices.Union]
        public readonly struct Result : Result.IUnionMembers, global::Foam.IStepResult<Result, global::System.Int32>
        {
            private readonly byte _tag;
            private readonly object? _reference;
            private readonly global::System.Int32 _case1;

            private Result(object? value, byte tag)
            {
                _reference = value;
                _tag = value is null ? (byte)0 : tag;
            }
            private Result(global::System.Int32 value)
            {
                _case1 = value;
                _tag = 1;
            }

            object IUnionMembers.Value => _tag switch
            {
                1 => _case1,
                2 => _reference,
                _ => (object?)null,
            };
            bool IUnionMembers.HasValue => _tag != 0;

            bool IUnionMembers.TryGetValue(out global::System.Int32 value)
            {
                value = _tag == 1 ? _case1 : default!;
                return _tag == 1;
            }

            bool IUnionMembers.TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value)
            {
                if (_tag != 1 && _reference is global::Prices.NonPositive reference)
                {
                    value = reference;
                    return true;
                }
                value = default!;
                return false;
            }

            public bool IsOk => _tag == 1;
            public global::System.Int32 Value => IsOk ? _case1 : throw new global::System.InvalidOperationException("The step failed. Read Error, or check IsOk first.");

            public bool TryGetValue(out global::System.Int32 value)
            {
                value = IsOk ? _case1 : default!;
                return IsOk;
            }

            public global::Billing.Factory.Error Error
            {
                get
                {
                    if (_tag == 2) return (global::Prices.NonPositive)_reference!;
                    return default;
                }
            }

            public bool TryGetError(out global::Billing.Factory.Error error)
            {
                error = Error;
                return _tag > 1;
            }

            public global::Foam.Result<global::System.Int32> ToResult() => _tag switch
            {
                1 => global::Foam.Flow.Ok<global::System.Int32>(_case1),
                2 => global::Foam.Flow.Error((global::Prices.NonPositive)_reference!),
                _ => throw new global::System.InvalidOperationException("The replacement returned no outcome."),
            };

            public static Result From(global::Foam.Result<global::System.Int32> result)
            {
                if (result.IsOk) return new Result(result.Value);
                var failure = result.Error;
                if (failure.Type == typeof(global::Prices.NonPositive)) return new Result((global::Prices.NonPositive)failure.Value, 2);
                throw new global::System.InvalidOperationException($"Unexpected failure '{result.Error.Type}' in Billing.Factory.");
            }

            public interface IUnionMembers
            {
                object Value { get; }
                bool HasValue { get; }
                bool TryGetValue(out global::System.Int32 value);
                bool TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value);

                static Result Create(global::System.Int32 value) => new(value);
                static Result Create(global::Prices.NonPositive value) => new(value, 2);
            }
        }
        public static global::Foam.Plan<global::Billing.Factory, global::System.Int32> Plan => __FoamPlanHolder.Plan;
        global::Foam.IPlan<global::System.Int32> global::Foam.IStep<global::System.Int32>.Plan => Plan;
    }
}

```

## Output · Foam.Root.Billing.MapProjection.g.cs

```csharp
// <auto-generated/>
#nullable enable
#nullable disable warnings
#pragma warning disable CS1591, CS0612, CS0618
namespace Billing
{
    public static partial class Steps
    {
        [global::Foam.StepFactoryAttribute]
        public static MapProjection MapProjection([global::Foam.EnsuresAttribute<global::Prices.Positive>] global::Prices.Cents amount)
            => new MapProjection(amount);
    }

    [global::Foam.StepContractAttribute(typeof(global::Prices.NonPositive))]
    partial record MapProjection : global::Foam.IStep<global::System.Int32, MapProjection.Error>, global::Foam.ITypedStep<global::System.Int32, MapProjection.Result>
    {
        [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
        [global::System.Runtime.CompilerServices.CompilerGenerated]
        public static implicit operator global::Foam.Result<global::System.Int32>(MapProjection step) => global::Foam.Flow.Ok((global::Foam.IStep<global::System.Int32>)step);
        [global::System.Runtime.CompilerServices.Union]
        public readonly struct Error : Error.IUnionMembers
        {
            private readonly byte _tag;
            private readonly object? _reference;

            private Error(object? value, byte tag)
            {
                _reference = value;
                _tag = value is null ? (byte)0 : tag;
            }

            object? IUnionMembers.Value => _tag switch
            {
                1 => _reference,
                _ => null,
            };
            bool IUnionMembers.HasValue => _tag != 0;

            bool IUnionMembers.TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value)
            {
                if (_reference is global::Prices.NonPositive reference)
                {
                    value = reference;
                    return true;
                }
                value = default!;
                return false;
            }

            public interface IUnionMembers
            {
                object? Value { get; }
                bool HasValue { get; }
                bool TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value);

                static Error Create(global::Prices.NonPositive value) => new(value, 1);
            }
        }
        public static global::Foam.StepReplacement Replace(global::System.Func<MapProjection, global::Foam.StepContext, global::System.Threading.Tasks.ValueTask<Result>> replacement)
        {
            global::System.ArgumentNullException.ThrowIfNull(replacement);

            return new global::Foam.StepReplacement.For<MapProjection, global::System.Int32>(
                [global::System.Diagnostics.StackTraceHidden] async (step, context) => (await replacement(step, context).ConfigureAwait(false)).ToResult());
        }
        [global::System.Runtime.CompilerServices.Union]
        public readonly struct Result : Result.IUnionMembers, global::Foam.IStepResult<Result, global::System.Int32>
        {
            private readonly byte _tag;
            private readonly object? _reference;
            private readonly global::System.Int32 _case1;

            private Result(object? value, byte tag)
            {
                _reference = value;
                _tag = value is null ? (byte)0 : tag;
            }
            private Result(global::System.Int32 value)
            {
                _case1 = value;
                _tag = 1;
            }

            object IUnionMembers.Value => _tag switch
            {
                1 => _case1,
                2 => _reference,
                _ => (object?)null,
            };
            bool IUnionMembers.HasValue => _tag != 0;

            bool IUnionMembers.TryGetValue(out global::System.Int32 value)
            {
                value = _tag == 1 ? _case1 : default!;
                return _tag == 1;
            }

            bool IUnionMembers.TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value)
            {
                if (_tag != 1 && _reference is global::Prices.NonPositive reference)
                {
                    value = reference;
                    return true;
                }
                value = default!;
                return false;
            }

            public bool IsOk => _tag == 1;
            public global::System.Int32 Value => IsOk ? _case1 : throw new global::System.InvalidOperationException("The step failed. Read Error, or check IsOk first.");

            public bool TryGetValue(out global::System.Int32 value)
            {
                value = IsOk ? _case1 : default!;
                return IsOk;
            }

            public global::Billing.MapProjection.Error Error
            {
                get
                {
                    if (_tag == 2) return (global::Prices.NonPositive)_reference!;
                    return default;
                }
            }

            public bool TryGetError(out global::Billing.MapProjection.Error error)
            {
                error = Error;
                return _tag > 1;
            }

            public global::Foam.Result<global::System.Int32> ToResult() => _tag switch
            {
                1 => global::Foam.Flow.Ok<global::System.Int32>(_case1),
                2 => global::Foam.Flow.Error((global::Prices.NonPositive)_reference!),
                _ => throw new global::System.InvalidOperationException("The replacement returned no outcome."),
            };

            public static Result From(global::Foam.Result<global::System.Int32> result)
            {
                if (result.IsOk) return new Result(result.Value);
                var failure = result.Error;
                if (failure.Type == typeof(global::Prices.NonPositive)) return new Result((global::Prices.NonPositive)failure.Value, 2);
                throw new global::System.InvalidOperationException($"Unexpected failure '{result.Error.Type}' in Billing.MapProjection.");
            }

            public interface IUnionMembers
            {
                object Value { get; }
                bool HasValue { get; }
                bool TryGetValue(out global::System.Int32 value);
                bool TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value);

                static Result Create(global::System.Int32 value) => new(value);
                static Result Create(global::Prices.NonPositive value) => new(value, 2);
            }
        }
        public static global::Foam.Plan<global::Billing.MapProjection, global::System.Int32> Plan => __FoamPlanHolder.Plan;
        global::Foam.IPlan<global::System.Int32> global::Foam.IStep<global::System.Int32>.Plan => Plan;
    }
}

```

## Output · Foam.Root.Billing.OkPayload.g.cs

```csharp
// <auto-generated/>
#nullable enable
#nullable disable warnings
#pragma warning disable CS1591, CS0612, CS0618
namespace Billing
{
    public static partial class Steps
    {
        [global::Foam.StepFactoryAttribute]
        public static OkPayload OkPayload([global::Foam.EnsuresAttribute<global::Prices.Positive>] global::Prices.Cents amount)
            => new OkPayload(amount);
    }

    [global::Foam.StepContractAttribute(typeof(global::Prices.NonPositive))]
    partial record OkPayload : global::Foam.IStep<global::System.Int32, OkPayload.Error>, global::Foam.ITypedStep<global::System.Int32, OkPayload.Result>
    {
        [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
        [global::System.Runtime.CompilerServices.CompilerGenerated]
        public static implicit operator global::Foam.Result<global::System.Int32>(OkPayload step) => global::Foam.Flow.Ok((global::Foam.IStep<global::System.Int32>)step);
        [global::System.Runtime.CompilerServices.Union]
        public readonly struct Error : Error.IUnionMembers
        {
            private readonly byte _tag;
            private readonly object? _reference;

            private Error(object? value, byte tag)
            {
                _reference = value;
                _tag = value is null ? (byte)0 : tag;
            }

            object? IUnionMembers.Value => _tag switch
            {
                1 => _reference,
                _ => null,
            };
            bool IUnionMembers.HasValue => _tag != 0;

            bool IUnionMembers.TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value)
            {
                if (_reference is global::Prices.NonPositive reference)
                {
                    value = reference;
                    return true;
                }
                value = default!;
                return false;
            }

            public interface IUnionMembers
            {
                object? Value { get; }
                bool HasValue { get; }
                bool TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value);

                static Error Create(global::Prices.NonPositive value) => new(value, 1);
            }
        }
        public static global::Foam.StepReplacement Replace(global::System.Func<OkPayload, global::Foam.StepContext, global::System.Threading.Tasks.ValueTask<Result>> replacement)
        {
            global::System.ArgumentNullException.ThrowIfNull(replacement);

            return new global::Foam.StepReplacement.For<OkPayload, global::System.Int32>(
                [global::System.Diagnostics.StackTraceHidden] async (step, context) => (await replacement(step, context).ConfigureAwait(false)).ToResult());
        }
        [global::System.Runtime.CompilerServices.Union]
        public readonly struct Result : Result.IUnionMembers, global::Foam.IStepResult<Result, global::System.Int32>
        {
            private readonly byte _tag;
            private readonly object? _reference;
            private readonly global::System.Int32 _case1;

            private Result(object? value, byte tag)
            {
                _reference = value;
                _tag = value is null ? (byte)0 : tag;
            }
            private Result(global::System.Int32 value)
            {
                _case1 = value;
                _tag = 1;
            }

            object IUnionMembers.Value => _tag switch
            {
                1 => _case1,
                2 => _reference,
                _ => (object?)null,
            };
            bool IUnionMembers.HasValue => _tag != 0;

            bool IUnionMembers.TryGetValue(out global::System.Int32 value)
            {
                value = _tag == 1 ? _case1 : default!;
                return _tag == 1;
            }

            bool IUnionMembers.TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value)
            {
                if (_tag != 1 && _reference is global::Prices.NonPositive reference)
                {
                    value = reference;
                    return true;
                }
                value = default!;
                return false;
            }

            public bool IsOk => _tag == 1;
            public global::System.Int32 Value => IsOk ? _case1 : throw new global::System.InvalidOperationException("The step failed. Read Error, or check IsOk first.");

            public bool TryGetValue(out global::System.Int32 value)
            {
                value = IsOk ? _case1 : default!;
                return IsOk;
            }

            public global::Billing.OkPayload.Error Error
            {
                get
                {
                    if (_tag == 2) return (global::Prices.NonPositive)_reference!;
                    return default;
                }
            }

            public bool TryGetError(out global::Billing.OkPayload.Error error)
            {
                error = Error;
                return _tag > 1;
            }

            public global::Foam.Result<global::System.Int32> ToResult() => _tag switch
            {
                1 => global::Foam.Flow.Ok<global::System.Int32>(_case1),
                2 => global::Foam.Flow.Error((global::Prices.NonPositive)_reference!),
                _ => throw new global::System.InvalidOperationException("The replacement returned no outcome."),
            };

            public static Result From(global::Foam.Result<global::System.Int32> result)
            {
                if (result.IsOk) return new Result(result.Value);
                var failure = result.Error;
                if (failure.Type == typeof(global::Prices.NonPositive)) return new Result((global::Prices.NonPositive)failure.Value, 2);
                throw new global::System.InvalidOperationException($"Unexpected failure '{result.Error.Type}' in Billing.OkPayload.");
            }

            public interface IUnionMembers
            {
                object Value { get; }
                bool HasValue { get; }
                bool TryGetValue(out global::System.Int32 value);
                bool TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value);

                static Result Create(global::System.Int32 value) => new(value);
                static Result Create(global::Prices.NonPositive value) => new(value, 2);
            }
        }
        public static global::Foam.Plan<global::Billing.OkPayload, global::System.Int32> Plan => __FoamPlanHolder.Plan;
        global::Foam.IPlan<global::System.Int32> global::Foam.IStep<global::System.Int32>.Plan => Plan;
    }
}

```

## Output · Foam.Root.Billing.QueryPredicate.g.cs

```csharp
// <auto-generated/>
#nullable enable
#nullable disable warnings
#pragma warning disable CS1591, CS0612, CS0618
namespace Billing
{
    public static partial class Steps
    {
        [global::Foam.StepFactoryAttribute]
        public static QueryPredicate QueryPredicate(global::Prices.Cents amount)
            => new QueryPredicate(amount);
    }

    [global::Foam.StepContractAttribute(typeof(global::Prices.NonPositive))]
    partial record QueryPredicate : global::Foam.IStep<global::System.Int32, QueryPredicate.Error>, global::Foam.ITypedStep<global::System.Int32, QueryPredicate.Result>
    {
        [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
        [global::System.Runtime.CompilerServices.CompilerGenerated]
        public static implicit operator global::Foam.Result<global::System.Int32>(QueryPredicate step) => global::Foam.Flow.Ok((global::Foam.IStep<global::System.Int32>)step);
        [global::System.Runtime.CompilerServices.Union]
        public readonly struct Error : Error.IUnionMembers
        {
            private readonly byte _tag;
            private readonly object? _reference;

            private Error(object? value, byte tag)
            {
                _reference = value;
                _tag = value is null ? (byte)0 : tag;
            }

            object? IUnionMembers.Value => _tag switch
            {
                1 => _reference,
                _ => null,
            };
            bool IUnionMembers.HasValue => _tag != 0;

            bool IUnionMembers.TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value)
            {
                if (_reference is global::Prices.NonPositive reference)
                {
                    value = reference;
                    return true;
                }
                value = default!;
                return false;
            }

            public interface IUnionMembers
            {
                object? Value { get; }
                bool HasValue { get; }
                bool TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value);

                static Error Create(global::Prices.NonPositive value) => new(value, 1);
            }
        }
        public static global::Foam.StepReplacement Replace(global::System.Func<QueryPredicate, global::Foam.StepContext, global::System.Threading.Tasks.ValueTask<Result>> replacement)
        {
            global::System.ArgumentNullException.ThrowIfNull(replacement);

            return new global::Foam.StepReplacement.For<QueryPredicate, global::System.Int32>(
                [global::System.Diagnostics.StackTraceHidden] async (step, context) => (await replacement(step, context).ConfigureAwait(false)).ToResult());
        }
        [global::System.Runtime.CompilerServices.Union]
        public readonly struct Result : Result.IUnionMembers, global::Foam.IStepResult<Result, global::System.Int32>
        {
            private readonly byte _tag;
            private readonly object? _reference;
            private readonly global::System.Int32 _case1;

            private Result(object? value, byte tag)
            {
                _reference = value;
                _tag = value is null ? (byte)0 : tag;
            }
            private Result(global::System.Int32 value)
            {
                _case1 = value;
                _tag = 1;
            }

            object IUnionMembers.Value => _tag switch
            {
                1 => _case1,
                2 => _reference,
                _ => (object?)null,
            };
            bool IUnionMembers.HasValue => _tag != 0;

            bool IUnionMembers.TryGetValue(out global::System.Int32 value)
            {
                value = _tag == 1 ? _case1 : default!;
                return _tag == 1;
            }

            bool IUnionMembers.TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value)
            {
                if (_tag != 1 && _reference is global::Prices.NonPositive reference)
                {
                    value = reference;
                    return true;
                }
                value = default!;
                return false;
            }

            public bool IsOk => _tag == 1;
            public global::System.Int32 Value => IsOk ? _case1 : throw new global::System.InvalidOperationException("The step failed. Read Error, or check IsOk first.");

            public bool TryGetValue(out global::System.Int32 value)
            {
                value = IsOk ? _case1 : default!;
                return IsOk;
            }

            public global::Billing.QueryPredicate.Error Error
            {
                get
                {
                    if (_tag == 2) return (global::Prices.NonPositive)_reference!;
                    return default;
                }
            }

            public bool TryGetError(out global::Billing.QueryPredicate.Error error)
            {
                error = Error;
                return _tag > 1;
            }

            public global::Foam.Result<global::System.Int32> ToResult() => _tag switch
            {
                1 => global::Foam.Flow.Ok<global::System.Int32>(_case1),
                2 => global::Foam.Flow.Error((global::Prices.NonPositive)_reference!),
                _ => throw new global::System.InvalidOperationException("The replacement returned no outcome."),
            };

            public static Result From(global::Foam.Result<global::System.Int32> result)
            {
                if (result.IsOk) return new Result(result.Value);
                var failure = result.Error;
                if (failure.Type == typeof(global::Prices.NonPositive)) return new Result((global::Prices.NonPositive)failure.Value, 2);
                throw new global::System.InvalidOperationException($"Unexpected failure '{result.Error.Type}' in Billing.QueryPredicate.");
            }

            public interface IUnionMembers
            {
                object Value { get; }
                bool HasValue { get; }
                bool TryGetValue(out global::System.Int32 value);
                bool TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value);

                static Result Create(global::System.Int32 value) => new(value);
                static Result Create(global::Prices.NonPositive value) => new(value, 2);
            }
        }
        public static global::Foam.Plan<global::Billing.QueryPredicate, global::System.Int32> Plan => __FoamPlanHolder.Plan;
        global::Foam.IPlan<global::System.Int32> global::Foam.IStep<global::System.Int32>.Plan => Plan;
    }
}

```

## Output · Foam.Root.Prices.S.CheckWhole.g.cs

```csharp
// <auto-generated/>
#nullable enable
#nullable disable warnings
#pragma warning disable CS1591, CS0612, CS0618
namespace Prices
{
    public static partial class SExtensions
    {
        extension(global::Prices.S)
        {
            [global::Foam.StepFactoryAttribute]
            public static global::Prices.S.CheckWhole CheckWhole([global::Foam.EnsuresAttribute<global::Prices.Positive>] global::Prices.Dollars amount)
                => new global::Prices.S.CheckWhole(amount);
        }
    }

    partial class S
    {
        [global::Foam.StepContractAttribute(typeof(global::Prices.NonPositive))]
        partial record CheckWhole : global::Foam.IStep<global::Foam.Unit, CheckWhole.Error>, global::Foam.ITypedStep<global::Foam.Unit, CheckWhole.Result>
        {
            [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
            [global::System.Runtime.CompilerServices.CompilerGenerated]
            public static implicit operator global::Foam.Result<global::Foam.Unit>(CheckWhole step) => global::Foam.Flow.Ok((global::Foam.IStep<global::Foam.Unit>)step);
            [global::System.Runtime.CompilerServices.Union]
            public readonly struct Error : Error.IUnionMembers
            {
                private readonly byte _tag;
                private readonly object? _reference;

                private Error(object? value, byte tag)
                {
                    _reference = value;
                    _tag = value is null ? (byte)0 : tag;
                }

                object? IUnionMembers.Value => _tag switch
                {
                    1 => _reference,
                    _ => null,
                };
                bool IUnionMembers.HasValue => _tag != 0;

                bool IUnionMembers.TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value)
                {
                    if (_reference is global::Prices.NonPositive reference)
                    {
                        value = reference;
                        return true;
                    }
                    value = default!;
                    return false;
                }

                public interface IUnionMembers
                {
                    object? Value { get; }
                    bool HasValue { get; }
                    bool TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value);

                    static Error Create(global::Prices.NonPositive value) => new(value, 1);
                }
            }
            public static global::Foam.StepReplacement Replace(global::System.Func<CheckWhole, global::Foam.StepContext, global::System.Threading.Tasks.ValueTask<Result>> replacement)
            {
                global::System.ArgumentNullException.ThrowIfNull(replacement);

                return new global::Foam.StepReplacement.For<CheckWhole, global::Foam.Unit>(
                    [global::System.Diagnostics.StackTraceHidden] async (step, context) => (await replacement(step, context).ConfigureAwait(false)).ToResult());
            }
            [global::System.Runtime.CompilerServices.Union]
            public readonly struct Result : Result.IUnionMembers, global::Foam.IStepResult<Result, global::Foam.Unit>
            {
                private readonly byte _tag;
                private readonly object? _reference;
                private readonly global::Foam.Unit _case1;

                private Result(object? value, byte tag)
                {
                    _reference = value;
                    _tag = value is null ? (byte)0 : tag;
                }
                private Result(global::Foam.Unit value)
                {
                    _case1 = value;
                    _tag = 1;
                }

                object IUnionMembers.Value => _tag switch
                {
                    1 => _case1,
                    2 => _reference,
                    _ => (object?)null,
                };
                bool IUnionMembers.HasValue => _tag != 0;

                bool IUnionMembers.TryGetValue(out global::Foam.Unit value)
                {
                    value = _tag == 1 ? _case1 : default!;
                    return _tag == 1;
                }

                bool IUnionMembers.TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value)
                {
                    if (_tag != 1 && _reference is global::Prices.NonPositive reference)
                    {
                        value = reference;
                        return true;
                    }
                    value = default!;
                    return false;
                }

                public bool IsOk => _tag == 1;
                public global::Foam.Unit Value => IsOk ? _case1 : throw new global::System.InvalidOperationException("The step failed. Read Error, or check IsOk first.");

                public bool TryGetValue(out global::Foam.Unit value)
                {
                    value = IsOk ? _case1 : default!;
                    return IsOk;
                }

                public global::Prices.S.CheckWhole.Error Error
                {
                    get
                    {
                        if (_tag == 2) return (global::Prices.NonPositive)_reference!;
                        return default;
                    }
                }

                public bool TryGetError(out global::Prices.S.CheckWhole.Error error)
                {
                    error = Error;
                    return _tag > 1;
                }

                public global::Foam.Result<global::Foam.Unit> ToResult() => _tag switch
                {
                    1 => global::Foam.Flow.Ok<global::Foam.Unit>(_case1),
                    2 => global::Foam.Flow.Error((global::Prices.NonPositive)_reference!),
                    _ => throw new global::System.InvalidOperationException("The replacement returned no outcome."),
                };

                public static Result From(global::Foam.Result<global::Foam.Unit> result)
                {
                    if (result.IsOk) return new Result(result.Value);
                    var failure = result.Error;
                    if (failure.Type == typeof(global::Prices.NonPositive)) return new Result((global::Prices.NonPositive)failure.Value, 2);
                    throw new global::System.InvalidOperationException($"Unexpected failure '{result.Error.Type}' in Prices.S.CheckWhole.");
                }

                public interface IUnionMembers
                {
                    object Value { get; }
                    bool HasValue { get; }
                    bool TryGetValue(out global::Foam.Unit value);
                    bool TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Prices.NonPositive value);

                    static Result Create(global::Foam.Unit value) => new(value);
                    static Result Create(global::Prices.NonPositive value) => new(value, 2);
                }
            }
            public static global::Foam.Plan<global::Prices.S.CheckWhole, global::Foam.Unit> Plan => __FoamPlanHolder.Plan;
            global::Foam.IPlan<global::Foam.Unit> global::Foam.IStep<global::Foam.Unit>.Plan => Plan;
        }
    }
}

```
