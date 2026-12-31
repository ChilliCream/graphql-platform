# Link_Should_RequireEvidenceFromBothBranches_When_AValueIsReadAfterTheJoin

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
[Step] public sealed partial record BothChecked(Cents Amount, Cents Other, bool First)
{
    private IStep<int> Execute()
        => (First ? Ok(Amount).Do(value => Check(value)) : Ok(Other).Do(value => Check(value)))
            .Then(value => Read(value));
}

[Step] public sealed partial record OneChecked(Cents Amount, Cents Other, bool First)
{
    private IStep<int> Execute()
        => (First ? Ok(Amount).Do(value => Check(value)) : (IStep<Cents>)Ok(Other))
            .Then(value => Read(value));
}

[Step] public sealed partial record Promise([Ensures<Positive>] Cents Amount, bool First)
{
    private IStep<Unit> Execute() => First ? (IStep<Unit>)Check(Amount) : Ok();
}

[Step] public sealed partial record KeptPromise([Ensures<Positive>] Cents Amount, bool First)
{
    private IStep<Unit> Execute() => First ? (IStep<Unit>)Check(Amount) : Check(Amount);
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
    "Location": "Steps.cs: (16,32)-(16,37)",
    "MessageFormat": "{0}",
    "Message": "'Read(value)' requires 'Positive' on input 'Amount' with value 'value'. The path 'Ok(Other) at line 16' reaches the call without that fact. Check the same value before the call using 'KeptPromise', 'Prices.S.Check': 'global::Foam.Flow.Ok(value).Do(checkedValue => global::Prices.S.Check(checkedValue)).Then(checkedValue => Read(checkedValue))'. Do not assign to the checked name in Execute. A written name carries no facts. See https://chillicream.com/docs/foam/diagnostics/foam401 or docs/diagnostics/foam401.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [
      "Steps.cs: (15,73)-(15,82)"
    ],
    "Properties": {
      "foam.candidates": "Billing.KeptPromise;Prices.S.Check",
      "foam.docs": "docs/diagnostics/foam401.md",
      "foam.fact": "global::Prices.Positive",
      "foam.fix": "",
      "foam.input": "Amount",
      "foam.step": "Prices.S.Read"
    }
  },
  {
    "Id": "FOAM402",
    "Title": "Unproven postcondition",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (19,36)-(19,43)",
    "MessageFormat": "{0}",
    "Message": "'Promise' does not establish 'Positive' on 'Amount'. The successful path 'Ok() at line 22' lacks that fact. Establish 'Positive' on 'Amount' before returning success on that path. Do not add another Ensures annotation to stand in for a check. See https://chillicream.com/docs/foam/diagnostics/foam402 or docs/diagnostics/foam402.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [
      "Steps.cs: (21,74)-(21,78)"
    ],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam402.md",
      "foam.fact": "global::Prices.Positive",
      "foam.fix": "",
      "foam.input": "Amount",
      "foam.step": "Billing.Promise"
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

## Output · Foam.PlanNodes.Billing.BothChecked.0.g.cs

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
partial record BothChecked
{
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    [global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    public async global::System.Threading.Tasks.ValueTask<global::Foam.Result<global::System.Int32>> RunAsync(global::Foam.StepContext context)
    {
        #line hidden
        context.CancellationToken.ThrowIfCancellationRequested();
        var condition = Execute_Condition_Cents();
        global::System.Int32 value;
        if (condition)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var value2 = Execute_Ok_Cents();

            context.CancellationToken.ThrowIfCancellationRequested();
        #line 9 "Steps.cs"
            var checkResult = await context.CallAsync<global::Foam.Unit, global::Prices.S.Check>(Execute_Call_Check(value2), typeof(BothChecked), 1).ConfigureAwait(false);
        #line hidden
            if (!checkResult.IsOk)
            {
                return checkResult.Error;
            }

            context.CancellationToken.ThrowIfCancellationRequested();
        #line 10 "Steps.cs"
            var readResult = await context.CallAsync<global::System.Int32, global::Prices.S.Read>(Execute_Call_Read(value2), typeof(BothChecked), 1).ConfigureAwait(false);
        #line hidden
            if (!readResult.IsOk)
            {
                return readResult.Error;
            }
            var read = readResult.Value;
            value = read;
        }
        else
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var value3 = Execute_Ok_Cents2();

            context.CancellationToken.ThrowIfCancellationRequested();
        #line 9 "Steps.cs"
            var check2Result = await context.CallAsync<global::Foam.Unit, global::Prices.S.Check>(Execute_Call_Check2(value3), typeof(BothChecked), 2).ConfigureAwait(false);
        #line hidden
            if (!check2Result.IsOk)
            {
                return check2Result.Error;
            }

            context.CancellationToken.ThrowIfCancellationRequested();
        #line 10 "Steps.cs"
            var read2Result = await context.CallAsync<global::System.Int32, global::Prices.S.Read>(Execute_Call_Read2(value3), typeof(BothChecked), 1).ConfigureAwait(false);
        #line hidden
            if (!read2Result.IsOk)
            {
                return read2Result.Error;
            }
            var read2 = read2Result.Value;
            value = read2;
        }

        return global::Foam.Flow.Ok<global::System.Int32>(value);
        #line default
    }
    private static class __FoamPlanHolder
    {
        internal static readonly global::Foam.ParameterNode<global::Prices.Cents> Variable___prepared = global::Foam.PlanNode.Parameter<global::Prices.Cents>("__prepared", new global::Foam.SourceLocation("Steps.cs", 9, 21));
        internal static readonly global::Foam.ParameterNode<global::Prices.Cents> Variable_value = global::Foam.PlanNode.Parameter<global::Prices.Cents>("value", new global::Foam.SourceLocation("Steps.cs", 9, 21));
        internal static readonly global::Foam.ParameterNode<global::Prices.Cents> Variable_value_ = global::Foam.PlanNode.Parameter<global::Prices.Cents>("value", new global::Foam.SourceLocation("Steps.cs", 9, 12));
        internal static readonly global::Foam.ParameterNode<global::Prices.Cents> Variable___prepared2 = global::Foam.PlanNode.Parameter<global::Prices.Cents>("__prepared2", new global::Foam.SourceLocation("Steps.cs", 9, 60));
        internal static readonly global::Foam.ParameterNode<global::Prices.Cents> Variable_value__ = global::Foam.PlanNode.Parameter<global::Prices.Cents>("value", new global::Foam.SourceLocation("Steps.cs", 9, 60));
        internal static readonly global::Foam.ParameterNode<global::Prices.Cents> Variable_value___ = global::Foam.PlanNode.Parameter<global::Prices.Cents>("value", new global::Foam.SourceLocation("Steps.cs", 9, 12));
        internal static readonly global::Foam.Plan<BothChecked, global::System.Int32> Plan = new(__FoamBuildNodes()) { IsRunByStepEntry = true };
    }
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    public static global::Foam.PlanNode<BothChecked, global::System.Int32> __FoamSharedPlan => __FoamPlanHolder.Plan.Root;
    private static global::Foam.PlanNode<BothChecked, global::System.Int32> __FoamBuildNodes()
    {
        var node0 = global::Foam.PlanNode.Ok<BothChecked, bool>([global::System.Diagnostics.StackTraceHidden] static (ref BothChecked self, global::Foam.Scope scope) => self.Execute_Condition_Cents(), new global::Foam.SourceLocation("Steps.cs", 9, 13));
        var node1 = global::Foam.PlanNode.Ok<BothChecked, global::Prices.Cents>([global::System.Diagnostics.StackTraceHidden] static (ref BothChecked self, global::Foam.Scope scope) => self.Execute_Ok_Cents(), new global::Foam.SourceLocation("Steps.cs", 9, 21));
        var node2 = global::Foam.PlanNode.Ok<BothChecked, global::Prices.Cents>([global::System.Diagnostics.StackTraceHidden] static (ref BothChecked self, global::Foam.Scope scope) => scope.Get(__FoamPlanHolder.Variable___prepared), new global::Foam.SourceLocation("Steps.cs", 9, 21), parametersRead: [__FoamPlanHolder.Variable___prepared]);
        var node3 = global::Foam.PlanNode.Call<BothChecked, global::Prices.S.Check, global::Foam.Unit>([global::System.Diagnostics.StackTraceHidden] static (ref BothChecked self, global::Foam.Scope scope) => self.Execute_Call_Check(scope.Get(__FoamPlanHolder.Variable_value)), static () => global::Prices.S.Check.__FoamSharedPlan, parametersRead: [__FoamPlanHolder.Variable_value], contract: new() { InputConditions = [new("Amount", [], ["global::Prices.Positive"])] }, declaredErrors: [typeof(global::Prices.NonPositive)], location: new global::Foam.SourceLocation("Steps.cs", 9, 44), call: 1);
        var node4 = global::Foam.PlanNode.Do(node2, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable_value, node3, new global::Foam.SourceLocation("Steps.cs", 9, 44)), new global::Foam.SourceLocation("Steps.cs", 9, 21));
        var node5 = global::Foam.PlanNode.CallAsync<BothChecked, global::Prices.S.Read, global::System.Int32>([global::System.Diagnostics.StackTraceHidden] static (ref BothChecked self, global::Foam.Scope scope) => self.Execute_Call_Read(scope.Get(__FoamPlanHolder.Variable_value_)), parametersRead: [__FoamPlanHolder.Variable_value_], contract: new() { InputConditions = [new("Amount", ["global::Prices.Positive"], [])] }, declaredErrors: [], location: new global::Foam.SourceLocation("Steps.cs", 10, 28), call: 1, isSynchronous: true);
        var node6 = global::Foam.PlanNode.Then(node4, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable_value_, node5, new global::Foam.SourceLocation("Steps.cs", 10, 28)), new global::Foam.SourceLocation("Steps.cs", 9, 12));
        var node7 = global::Foam.PlanNode.Then(node1, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable___prepared, node6, new global::Foam.SourceLocation("Steps.cs", 9, 21)), new global::Foam.SourceLocation("Steps.cs", 9, 21));
        var node8 = global::Foam.PlanNode.Ok<BothChecked, global::Prices.Cents>([global::System.Diagnostics.StackTraceHidden] static (ref BothChecked self, global::Foam.Scope scope) => self.Execute_Ok_Cents2(), new global::Foam.SourceLocation("Steps.cs", 9, 60));
        var node9 = global::Foam.PlanNode.Ok<BothChecked, global::Prices.Cents>([global::System.Diagnostics.StackTraceHidden] static (ref BothChecked self, global::Foam.Scope scope) => scope.Get(__FoamPlanHolder.Variable___prepared2), new global::Foam.SourceLocation("Steps.cs", 9, 60), parametersRead: [__FoamPlanHolder.Variable___prepared2]);
        var node10 = global::Foam.PlanNode.Call<BothChecked, global::Prices.S.Check, global::Foam.Unit>([global::System.Diagnostics.StackTraceHidden] static (ref BothChecked self, global::Foam.Scope scope) => self.Execute_Call_Check2(scope.Get(__FoamPlanHolder.Variable_value__)), static () => global::Prices.S.Check.__FoamSharedPlan, parametersRead: [__FoamPlanHolder.Variable_value__], contract: new() { InputConditions = [new("Amount", [], ["global::Prices.Positive"])] }, declaredErrors: [typeof(global::Prices.NonPositive)], location: new global::Foam.SourceLocation("Steps.cs", 9, 82), call: 2);
        var node11 = global::Foam.PlanNode.Do(node9, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable_value__, node10, new global::Foam.SourceLocation("Steps.cs", 9, 82)), new global::Foam.SourceLocation("Steps.cs", 9, 60));
        var node12 = global::Foam.PlanNode.CallAsync<BothChecked, global::Prices.S.Read, global::System.Int32>([global::System.Diagnostics.StackTraceHidden] static (ref BothChecked self, global::Foam.Scope scope) => self.Execute_Call_Read2(scope.Get(__FoamPlanHolder.Variable_value___)), parametersRead: [__FoamPlanHolder.Variable_value___], contract: new() { InputConditions = [new("Amount", ["global::Prices.Positive"], [])] }, declaredErrors: [], location: new global::Foam.SourceLocation("Steps.cs", 10, 28), call: 1, isSynchronous: true);
        var node13 = global::Foam.PlanNode.Then(node11, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable_value___, node12, new global::Foam.SourceLocation("Steps.cs", 10, 28)), new global::Foam.SourceLocation("Steps.cs", 9, 12));
        var node14 = global::Foam.PlanNode.Then(node8, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable___prepared2, node13, new global::Foam.SourceLocation("Steps.cs", 9, 60)), new global::Foam.SourceLocation("Steps.cs", 9, 60));
        var node15 = global::Foam.PlanNode.Conditional(node0, node7, node14, new global::Foam.SourceLocation("Steps.cs", 9, 13));
        return node15.WithCompiledAsync([global::System.Diagnostics.StackTraceHidden] static (ref BothChecked self, global::Foam.StepContext context) => self.RunAsync(context));
    }
    private bool Execute_Condition_Cents()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (9,13)-(9,17) 7 "Steps.cs"
return First;
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::Prices.Cents Execute_Ok_Cents()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (9,24)-(9,29) 9 "Steps.cs"
return ((Amount))!;
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::Prices.S.Check Execute_Call_Check(global::Prices.Cents value)
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (9,44)-(9,55) 7 "Steps.cs"
return Check(value);
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::Prices.S.Read Execute_Call_Read(global::Prices.Cents value)
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (10,28)-(10,38) 7 "Steps.cs"
return Read(value);
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::Prices.Cents Execute_Ok_Cents2()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (9,63)-(9,67) 9 "Steps.cs"
return ((Other))!;
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::Prices.S.Check Execute_Call_Check2(global::Prices.Cents value)
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (9,82)-(9,93) 7 "Steps.cs"
return Check(value);
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::Prices.S.Read Execute_Call_Read2(global::Prices.Cents value)
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (10,28)-(10,38) 7 "Steps.cs"
return Read(value);
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
}
}

```

## Output · Foam.PlanNodes.Billing.KeptPromise.0.g.cs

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
partial record KeptPromise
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
        #line 27 "Steps.cs"
            var checkResult = await context.CallAsync<global::Foam.Unit, global::Prices.S.Check>(Execute_Call_Check(), typeof(KeptPromise), 1).ConfigureAwait(false);
        #line hidden
            if (!checkResult.IsOk)
            {
                return checkResult.Error;
            }
            var check = checkResult.Value;
            value = check;
        }
        else
        {
            context.CancellationToken.ThrowIfCancellationRequested();
        #line 27 "Steps.cs"
            var check2Result = await context.CallAsync<global::Foam.Unit, global::Prices.S.Check>(Execute_Call_Check2(), typeof(KeptPromise), 2).ConfigureAwait(false);
        #line hidden
            if (!check2Result.IsOk)
            {
                return check2Result.Error;
            }
            var check2 = check2Result.Value;
            value = check2;
        }

        return global::Foam.Flow.Ok<global::Foam.Unit>(value);
        #line default
    }
    private static class __FoamPlanHolder
    {
        internal static readonly global::Foam.Plan<KeptPromise, global::Foam.Unit> Plan = new(__FoamBuildNodes()) { IsRunByStepEntry = true };
    }
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    public static global::Foam.PlanNode<KeptPromise, global::Foam.Unit> __FoamSharedPlan => __FoamPlanHolder.Plan.Root;
    private static global::Foam.PlanNode<KeptPromise, global::Foam.Unit> __FoamBuildNodes()
    {
        var node0 = global::Foam.PlanNode.Ok<KeptPromise, bool>([global::System.Diagnostics.StackTraceHidden] static (ref KeptPromise self, global::Foam.Scope scope) => self.Execute_Condition_Unit(), new global::Foam.SourceLocation("Steps.cs", 27, 38));
        var node1 = global::Foam.PlanNode.Call<KeptPromise, global::Prices.S.Check, global::Foam.Unit>([global::System.Diagnostics.StackTraceHidden] static (ref KeptPromise self, global::Foam.Scope scope) => self.Execute_Call_Check(), static () => global::Prices.S.Check.__FoamSharedPlan, parametersRead: [], contract: new() { InputConditions = [new("Amount", [], ["global::Prices.Positive"])] }, declaredErrors: [typeof(global::Prices.NonPositive)], location: new global::Foam.SourceLocation("Steps.cs", 27, 59), call: 1);
        var node2 = global::Foam.PlanNode.Call<KeptPromise, global::Prices.S.Check, global::Foam.Unit>([global::System.Diagnostics.StackTraceHidden] static (ref KeptPromise self, global::Foam.Scope scope) => self.Execute_Call_Check2(), static () => global::Prices.S.Check.__FoamSharedPlan, parametersRead: [], contract: new() { InputConditions = [new("Amount", [], ["global::Prices.Positive"])] }, declaredErrors: [typeof(global::Prices.NonPositive)], location: new global::Foam.SourceLocation("Steps.cs", 27, 75), call: 2);
        var node3 = global::Foam.PlanNode.Conditional(node0, node1, node2, new global::Foam.SourceLocation("Steps.cs", 27, 38));
        return node3.WithCompiledAsync([global::System.Diagnostics.StackTraceHidden] static (ref KeptPromise self, global::Foam.StepContext context) => self.RunAsync(context));
    }
    private bool Execute_Condition_Unit()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (27,38)-(27,42) 7 "Steps.cs"
return First;
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::Prices.S.Check Execute_Call_Check()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (27,59)-(27,71) 7 "Steps.cs"
return Check(Amount);
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::Prices.S.Check Execute_Call_Check2()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (27,75)-(27,87) 7 "Steps.cs"
return Check(Amount);
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
}
}

```

## Output · Foam.PlanNodes.Billing.OneChecked.0.g.cs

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
partial record OneChecked
{
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    [global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    public async global::System.Threading.Tasks.ValueTask<global::Foam.Result<global::System.Int32>> RunAsync(global::Foam.StepContext context)
    {
        #line hidden
        context.CancellationToken.ThrowIfCancellationRequested();
        var condition = Execute_Condition_Cents();
        global::System.Int32 value;
        if (condition)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var value2 = Execute_Ok_Cents();

            context.CancellationToken.ThrowIfCancellationRequested();
        #line 16 "Steps.cs"
            var checkResult = await context.CallAsync<global::Foam.Unit, global::Prices.S.Check>(Execute_Call_Check(value2), typeof(OneChecked), 1).ConfigureAwait(false);
        #line hidden
            if (!checkResult.IsOk)
            {
                return checkResult.Error;
            }

            context.CancellationToken.ThrowIfCancellationRequested();
        #line 17 "Steps.cs"
            var readResult = await context.CallAsync<global::System.Int32, global::Prices.S.Read>(Execute_Call_Read(value2), typeof(OneChecked), 1).ConfigureAwait(false);
        #line hidden
            if (!readResult.IsOk)
            {
                return readResult.Error;
            }
            var read = readResult.Value;
            value = read;
        }
        else
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var value3 = Execute_Ok_Cents2();

            context.CancellationToken.ThrowIfCancellationRequested();
        #line 17 "Steps.cs"
            var read2Result = await context.CallAsync<global::System.Int32, global::Prices.S.Read>(Execute_Call_Read2(value3), typeof(OneChecked), 1).ConfigureAwait(false);
        #line hidden
            if (!read2Result.IsOk)
            {
                return read2Result.Error;
            }
            var read2 = read2Result.Value;
            value = read2;
        }

        return global::Foam.Flow.Ok<global::System.Int32>(value);
        #line default
    }
    private static class __FoamPlanHolder
    {
        internal static readonly global::Foam.ParameterNode<global::Prices.Cents> Variable___prepared = global::Foam.PlanNode.Parameter<global::Prices.Cents>("__prepared", new global::Foam.SourceLocation("Steps.cs", 16, 21));
        internal static readonly global::Foam.ParameterNode<global::Prices.Cents> Variable_value = global::Foam.PlanNode.Parameter<global::Prices.Cents>("value", new global::Foam.SourceLocation("Steps.cs", 16, 21));
        internal static readonly global::Foam.ParameterNode<global::Prices.Cents> Variable_value_ = global::Foam.PlanNode.Parameter<global::Prices.Cents>("value", new global::Foam.SourceLocation("Steps.cs", 16, 12));
        internal static readonly global::Foam.ParameterNode<global::Prices.Cents> Variable___prepared2 = global::Foam.PlanNode.Parameter<global::Prices.Cents>("__prepared2", new global::Foam.SourceLocation("Steps.cs", 16, 74));
        internal static readonly global::Foam.ParameterNode<global::Prices.Cents> Variable_value__ = global::Foam.PlanNode.Parameter<global::Prices.Cents>("value", new global::Foam.SourceLocation("Steps.cs", 16, 12));
        internal static readonly global::Foam.Plan<OneChecked, global::System.Int32> Plan = new(__FoamBuildNodes()) { IsRunByStepEntry = true };
    }
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    public static global::Foam.PlanNode<OneChecked, global::System.Int32> __FoamSharedPlan => __FoamPlanHolder.Plan.Root;
    private static global::Foam.PlanNode<OneChecked, global::System.Int32> __FoamBuildNodes()
    {
        var node0 = global::Foam.PlanNode.Ok<OneChecked, bool>([global::System.Diagnostics.StackTraceHidden] static (ref OneChecked self, global::Foam.Scope scope) => self.Execute_Condition_Cents(), new global::Foam.SourceLocation("Steps.cs", 16, 13));
        var node1 = global::Foam.PlanNode.Ok<OneChecked, global::Prices.Cents>([global::System.Diagnostics.StackTraceHidden] static (ref OneChecked self, global::Foam.Scope scope) => self.Execute_Ok_Cents(), new global::Foam.SourceLocation("Steps.cs", 16, 21));
        var node2 = global::Foam.PlanNode.Ok<OneChecked, global::Prices.Cents>([global::System.Diagnostics.StackTraceHidden] static (ref OneChecked self, global::Foam.Scope scope) => scope.Get(__FoamPlanHolder.Variable___prepared), new global::Foam.SourceLocation("Steps.cs", 16, 21), parametersRead: [__FoamPlanHolder.Variable___prepared]);
        var node3 = global::Foam.PlanNode.Call<OneChecked, global::Prices.S.Check, global::Foam.Unit>([global::System.Diagnostics.StackTraceHidden] static (ref OneChecked self, global::Foam.Scope scope) => self.Execute_Call_Check(scope.Get(__FoamPlanHolder.Variable_value)), static () => global::Prices.S.Check.__FoamSharedPlan, parametersRead: [__FoamPlanHolder.Variable_value], contract: new() { InputConditions = [new("Amount", [], ["global::Prices.Positive"])] }, declaredErrors: [typeof(global::Prices.NonPositive)], location: new global::Foam.SourceLocation("Steps.cs", 16, 44), call: 1);
        var node4 = global::Foam.PlanNode.Do(node2, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable_value, node3, new global::Foam.SourceLocation("Steps.cs", 16, 44)), new global::Foam.SourceLocation("Steps.cs", 16, 21));
        var node5 = global::Foam.PlanNode.CallAsync<OneChecked, global::Prices.S.Read, global::System.Int32>([global::System.Diagnostics.StackTraceHidden] static (ref OneChecked self, global::Foam.Scope scope) => self.Execute_Call_Read(scope.Get(__FoamPlanHolder.Variable_value_)), parametersRead: [__FoamPlanHolder.Variable_value_], contract: new() { InputConditions = [new("Amount", ["global::Prices.Positive"], [])] }, declaredErrors: [], location: new global::Foam.SourceLocation("Steps.cs", 17, 28), call: 1, isSynchronous: true);
        var node6 = global::Foam.PlanNode.Then(node4, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable_value_, node5, new global::Foam.SourceLocation("Steps.cs", 17, 28)), new global::Foam.SourceLocation("Steps.cs", 16, 12));
        var node7 = global::Foam.PlanNode.Then(node1, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable___prepared, node6, new global::Foam.SourceLocation("Steps.cs", 16, 21)), new global::Foam.SourceLocation("Steps.cs", 16, 21));
        var node8 = global::Foam.PlanNode.Ok<OneChecked, global::Prices.Cents>([global::System.Diagnostics.StackTraceHidden] static (ref OneChecked self, global::Foam.Scope scope) => self.Execute_Ok_Cents2(), new global::Foam.SourceLocation("Steps.cs", 16, 74));
        var node9 = global::Foam.PlanNode.Ok<OneChecked, global::Prices.Cents>([global::System.Diagnostics.StackTraceHidden] static (ref OneChecked self, global::Foam.Scope scope) => scope.Get(__FoamPlanHolder.Variable___prepared2), new global::Foam.SourceLocation("Steps.cs", 16, 74), parametersRead: [__FoamPlanHolder.Variable___prepared2]);
        var node10 = global::Foam.PlanNode.CallAsync<OneChecked, global::Prices.S.Read, global::System.Int32>([global::System.Diagnostics.StackTraceHidden] static (ref OneChecked self, global::Foam.Scope scope) => self.Execute_Call_Read2(scope.Get(__FoamPlanHolder.Variable_value__)), parametersRead: [__FoamPlanHolder.Variable_value__], contract: new() { InputConditions = [new("Amount", ["global::Prices.Positive"], [])] }, declaredErrors: [], location: new global::Foam.SourceLocation("Steps.cs", 17, 28), call: 1, isSynchronous: true);
        var node11 = global::Foam.PlanNode.Then(node9, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable_value__, node10, new global::Foam.SourceLocation("Steps.cs", 17, 28)), new global::Foam.SourceLocation("Steps.cs", 16, 12));
        var node12 = global::Foam.PlanNode.Then(node8, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable___prepared2, node11, new global::Foam.SourceLocation("Steps.cs", 16, 74)), new global::Foam.SourceLocation("Steps.cs", 16, 74));
        var node13 = global::Foam.PlanNode.Conditional(node0, node7, node12, new global::Foam.SourceLocation("Steps.cs", 16, 13));
        return node13.WithCompiledAsync([global::System.Diagnostics.StackTraceHidden] static (ref OneChecked self, global::Foam.StepContext context) => self.RunAsync(context));
    }
    private bool Execute_Condition_Cents()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (16,13)-(16,17) 7 "Steps.cs"
return First;
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::Prices.Cents Execute_Ok_Cents()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (16,24)-(16,29) 9 "Steps.cs"
return ((Amount))!;
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::Prices.S.Check Execute_Call_Check(global::Prices.Cents value)
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (16,44)-(16,55) 7 "Steps.cs"
return Check(value);
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::Prices.S.Read Execute_Call_Read(global::Prices.Cents value)
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (17,28)-(17,38) 7 "Steps.cs"
return Read(value);
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::Prices.Cents Execute_Ok_Cents2()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (16,77)-(16,81) 9 "Steps.cs"
return ((Other))!;
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::Prices.S.Read Execute_Call_Read2(global::Prices.Cents value)
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (17,28)-(17,38) 7 "Steps.cs"
return Read(value);
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
}
}

```

## Output · Foam.PlanNodes.Billing.Promise.0.g.cs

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
partial record Promise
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
        #line 22 "Steps.cs"
            var checkResult = await context.CallAsync<global::Foam.Unit, global::Prices.S.Check>(Execute_Call_Check(), typeof(Promise), 1).ConfigureAwait(false);
        #line hidden
            if (!checkResult.IsOk)
            {
                return checkResult.Error;
            }
            var check = checkResult.Value;
            value = check;
        }
        else
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            value = default(global::Foam.Unit);
        }

        return global::Foam.Flow.Ok<global::Foam.Unit>(value);
        #line default
    }
    private static class __FoamPlanHolder
    {
        internal static readonly global::Foam.Plan<Promise, global::Foam.Unit> Plan = new(__FoamBuildNodes()) { IsRunByStepEntry = true };
    }
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    public static global::Foam.PlanNode<Promise, global::Foam.Unit> __FoamSharedPlan => __FoamPlanHolder.Plan.Root;
    private static global::Foam.PlanNode<Promise, global::Foam.Unit> __FoamBuildNodes()
    {
        var node0 = global::Foam.PlanNode.Ok<Promise, bool>([global::System.Diagnostics.StackTraceHidden] static (ref Promise self, global::Foam.Scope scope) => self.Execute_Condition_Unit(), new global::Foam.SourceLocation("Steps.cs", 22, 38));
        var node1 = global::Foam.PlanNode.Call<Promise, global::Prices.S.Check, global::Foam.Unit>([global::System.Diagnostics.StackTraceHidden] static (ref Promise self, global::Foam.Scope scope) => self.Execute_Call_Check(), static () => global::Prices.S.Check.__FoamSharedPlan, parametersRead: [], contract: new() { InputConditions = [new("Amount", [], ["global::Prices.Positive"])] }, declaredErrors: [typeof(global::Prices.NonPositive)], location: new global::Foam.SourceLocation("Steps.cs", 22, 59), call: 1);
        var node2 = global::Foam.PlanNode.Ok<Promise, global::Foam.Unit>(default(global::Foam.Unit), new global::Foam.SourceLocation("Steps.cs", 22, 75));
        var node3 = global::Foam.PlanNode.Conditional(node0, node1, node2, new global::Foam.SourceLocation("Steps.cs", 22, 38));
        return node3.WithCompiledAsync([global::System.Diagnostics.StackTraceHidden] static (ref Promise self, global::Foam.StepContext context) => self.RunAsync(context));
    }
    private bool Execute_Condition_Unit()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (22,38)-(22,42) 7 "Steps.cs"
return First;
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::Prices.S.Check Execute_Call_Check()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (22,59)-(22,71) 7 "Steps.cs"
return Check(Amount);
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

## Output · Foam.Root.Billing.BothChecked.g.cs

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
        public static BothChecked BothChecked(global::Prices.Cents amount, global::Prices.Cents other, global::System.Boolean first)
            => new BothChecked(amount, other, first);
    }

    [global::Foam.StepContractAttribute(typeof(global::Prices.NonPositive))]
    partial record BothChecked : global::Foam.IStep<global::System.Int32, BothChecked.Error>, global::Foam.ITypedStep<global::System.Int32, BothChecked.Result>
    {
        [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
        [global::System.Runtime.CompilerServices.CompilerGenerated]
        public static implicit operator global::Foam.Result<global::System.Int32>(BothChecked step) => global::Foam.Flow.Ok((global::Foam.IStep<global::System.Int32>)step);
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
        public static global::Foam.StepReplacement Replace(global::System.Func<BothChecked, global::Foam.StepContext, global::System.Threading.Tasks.ValueTask<Result>> replacement)
        {
            global::System.ArgumentNullException.ThrowIfNull(replacement);

            return new global::Foam.StepReplacement.For<BothChecked, global::System.Int32>(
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

            public global::Billing.BothChecked.Error Error
            {
                get
                {
                    if (_tag == 2) return (global::Prices.NonPositive)_reference!;
                    return default;
                }
            }

            public bool TryGetError(out global::Billing.BothChecked.Error error)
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
                throw new global::System.InvalidOperationException($"Unexpected failure '{result.Error.Type}' in Billing.BothChecked.");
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
        public static global::Foam.Plan<global::Billing.BothChecked, global::System.Int32> Plan => __FoamPlanHolder.Plan;
        global::Foam.IPlan<global::System.Int32> global::Foam.IStep<global::System.Int32>.Plan => Plan;
    }
}

```

## Output · Foam.Root.Billing.KeptPromise.g.cs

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
        public static KeptPromise KeptPromise([global::Foam.EnsuresAttribute<global::Prices.Positive>] global::Prices.Cents amount, global::System.Boolean first)
            => new KeptPromise(amount, first);
    }

    [global::Foam.StepContractAttribute(typeof(global::Prices.NonPositive))]
    partial record KeptPromise : global::Foam.IStep<global::Foam.Unit, KeptPromise.Error>, global::Foam.ITypedStep<global::Foam.Unit, KeptPromise.Result>
    {
        [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
        [global::System.Runtime.CompilerServices.CompilerGenerated]
        public static implicit operator global::Foam.Result<global::Foam.Unit>(KeptPromise step) => global::Foam.Flow.Ok((global::Foam.IStep<global::Foam.Unit>)step);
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
        public static global::Foam.StepReplacement Replace(global::System.Func<KeptPromise, global::Foam.StepContext, global::System.Threading.Tasks.ValueTask<Result>> replacement)
        {
            global::System.ArgumentNullException.ThrowIfNull(replacement);

            return new global::Foam.StepReplacement.For<KeptPromise, global::Foam.Unit>(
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

            public global::Billing.KeptPromise.Error Error
            {
                get
                {
                    if (_tag == 2) return (global::Prices.NonPositive)_reference!;
                    return default;
                }
            }

            public bool TryGetError(out global::Billing.KeptPromise.Error error)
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
                throw new global::System.InvalidOperationException($"Unexpected failure '{result.Error.Type}' in Billing.KeptPromise.");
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
        public static global::Foam.Plan<global::Billing.KeptPromise, global::Foam.Unit> Plan => __FoamPlanHolder.Plan;
        global::Foam.IPlan<global::Foam.Unit> global::Foam.IStep<global::Foam.Unit>.Plan => Plan;
    }
}

```

## Output · Foam.Root.Billing.OneChecked.g.cs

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
        public static OneChecked OneChecked(global::Prices.Cents amount, global::Prices.Cents other, global::System.Boolean first)
            => new OneChecked(amount, other, first);
    }

    [global::Foam.StepContractAttribute(typeof(global::Prices.NonPositive))]
    partial record OneChecked : global::Foam.IStep<global::System.Int32, OneChecked.Error>, global::Foam.ITypedStep<global::System.Int32, OneChecked.Result>
    {
        [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
        [global::System.Runtime.CompilerServices.CompilerGenerated]
        public static implicit operator global::Foam.Result<global::System.Int32>(OneChecked step) => global::Foam.Flow.Ok((global::Foam.IStep<global::System.Int32>)step);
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
        public static global::Foam.StepReplacement Replace(global::System.Func<OneChecked, global::Foam.StepContext, global::System.Threading.Tasks.ValueTask<Result>> replacement)
        {
            global::System.ArgumentNullException.ThrowIfNull(replacement);

            return new global::Foam.StepReplacement.For<OneChecked, global::System.Int32>(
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

            public global::Billing.OneChecked.Error Error
            {
                get
                {
                    if (_tag == 2) return (global::Prices.NonPositive)_reference!;
                    return default;
                }
            }

            public bool TryGetError(out global::Billing.OneChecked.Error error)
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
                throw new global::System.InvalidOperationException($"Unexpected failure '{result.Error.Type}' in Billing.OneChecked.");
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
        public static global::Foam.Plan<global::Billing.OneChecked, global::System.Int32> Plan => __FoamPlanHolder.Plan;
        global::Foam.IPlan<global::System.Int32> global::Foam.IStep<global::System.Int32>.Plan => Plan;
    }
}

```

## Output · Foam.Root.Billing.Promise.g.cs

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
        public static Promise Promise(global::Prices.Cents amount, global::System.Boolean first)
            => new Promise(amount, first);
    }

    [global::Foam.StepContractAttribute(typeof(global::Prices.NonPositive))]
    partial record Promise : global::Foam.IStep<global::Foam.Unit, Promise.Error>, global::Foam.ITypedStep<global::Foam.Unit, Promise.Result>
    {
        [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
        [global::System.Runtime.CompilerServices.CompilerGenerated]
        public static implicit operator global::Foam.Result<global::Foam.Unit>(Promise step) => global::Foam.Flow.Ok((global::Foam.IStep<global::Foam.Unit>)step);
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
        public static global::Foam.StepReplacement Replace(global::System.Func<Promise, global::Foam.StepContext, global::System.Threading.Tasks.ValueTask<Result>> replacement)
        {
            global::System.ArgumentNullException.ThrowIfNull(replacement);

            return new global::Foam.StepReplacement.For<Promise, global::Foam.Unit>(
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

            public global::Billing.Promise.Error Error
            {
                get
                {
                    if (_tag == 2) return (global::Prices.NonPositive)_reference!;
                    return default;
                }
            }

            public bool TryGetError(out global::Billing.Promise.Error error)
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
                throw new global::System.InvalidOperationException($"Unexpected failure '{result.Error.Type}' in Billing.Promise.");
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
        public static global::Foam.Plan<global::Billing.Promise, global::Foam.Unit> Plan => __FoamPlanHolder.Plan;
        global::Foam.IPlan<global::Foam.Unit> global::Foam.IStep<global::Foam.Unit>.Plan => Plan;
    }
}

```

## Output · Foam.Root.Prices.S.CheckMagnitude.g.cs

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
