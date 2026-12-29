# Analyze_Should_ReportConvertedSteps_When_TheOperatorCanExecute

## Input · Steps.cs

```csharp
using Foam;
using System.Threading.Tasks;

public readonly struct Scalar
{
    public static implicit operator StepPayload(Scalar value) => new();
}

public readonly struct OptionalScalar
{
    public static implicit operator StepPayload?(OptionalScalar? value) => new StepPayload();
}

public readonly struct Intermediate
{
    public static implicit operator int?(Intermediate? value) => 1;
}

public readonly struct StepPayload : IStep<int>
{
    public static implicit operator StepPayload(int value) => new();
    public static implicit operator StepPayload?(string? value) => new StepPayload();

    private static readonly Plan<StepPayload, int> s_plan = new(
        PlanNode.LeafAsync<StepPayload, int>(
            static (ref step, context) => step.Execute(context),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private ValueTask<Result<int>> Execute(StepContext context) => new(Flow.Ok(7));
}

[Step]
public sealed partial record Composition(Scalar Value, Scalar? Optional, short Id, short? OptionalId)
{
    private IStep<(
        StepPayload?, StepPayload?, StepPayload?, StepPayload?, StepPayload?,
        StepPayload?, StepPayload?, StepPayload?, object?)> Execute() =>
        from populated in Flow.Ok<StepPayload?>(new Scalar?(Value))
        from unknown in Flow.Ok<StepPayload?>(Optional)
        from reference in Flow.Ok<StepPayload?>((string?)null)
        from required in Flow.Ok<StepPayload?>((StepPayload)default(Scalar?)!)
        from nullable in Flow.Ok<StepPayload?>(default(OptionalScalar?))
        from convertedValue in Flow.Ok<StepPayload?>((short?)Id)
        from convertedUnknown in Flow.Ok<StepPayload?>(OptionalId)
        from convertedByOperator in Flow.Ok<StepPayload?>((int?)default(Intermediate?))
        from widened in Flow.Ok<object?>((StepPayload?)default(OptionalScalar?))
        select (populated, unknown, reference, required, nullable,
            convertedValue, convertedUnknown, convertedByOperator, widened);
}

[Step]
public sealed partial record Leaf(int Choice, Scalar Value, Scalar? Optional, short Id, short? OptionalId)
{
    private Result<StepPayload?> Execute() => Choice switch
    {
        0 => Flow.Ok<StepPayload?>(new Scalar?(Value)),
        1 => Flow.Ok<StepPayload?>(Optional),
        2 => Flow.Ok<StepPayload?>((string?)null),
        3 => Flow.Ok<StepPayload?>((StepPayload)default(Scalar?)!),
        4 => Flow.Ok<StepPayload?>(default(OptionalScalar?)),
        5 => Flow.Ok<StepPayload?>((short?)Id),
        6 => Flow.Ok<StepPayload?>(OptionalId),
        _ => Flow.Ok<StepPayload?>((int?)default(Intermediate?))
    };
}

[Step]
public sealed partial record WidenedLeaf
{
    private Result<object?> Execute() => Flow.Ok<object?>((StepPayload?)default(OptionalScalar?));
}
```

## Diagnostics

```json
[
  {
    "Id": "FOAM205",
    "Title": "Step used as data",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (40,48)-(40,66)",
    "MessageFormat": "{0}",
    "Message": "'new Scalar?(Value)' creates an unexecuted step in 'Composition'. 'Ok' treats the 'StepPayload' as data. Compose the step instead of returning it as data. See https://chillicream.com/docs/foam/diagnostics/foam205 or docs/diagnostics/foam205.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam205.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::Composition"
    }
  },
  {
    "Id": "FOAM205",
    "Title": "Step used as data",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (41,46)-(41,54)",
    "MessageFormat": "{0}",
    "Message": "'Optional' creates an unexecuted step in 'Composition'. 'Ok' treats the 'StepPayload' as data. Compose the step instead of returning it as data. See https://chillicream.com/docs/foam/diagnostics/foam205 or docs/diagnostics/foam205.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam205.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::Composition"
    }
  },
  {
    "Id": "FOAM205",
    "Title": "Step used as data",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (42,48)-(42,61)",
    "MessageFormat": "{0}",
    "Message": "'(string?)null' creates an unexecuted step in 'Composition'. 'Ok' treats the 'StepPayload?' as data. Compose the step instead of returning it as data. See https://chillicream.com/docs/foam/diagnostics/foam205 or docs/diagnostics/foam205.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam205.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::Composition"
    }
  },
  {
    "Id": "FOAM205",
    "Title": "Step used as data",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (43,47)-(43,77)",
    "MessageFormat": "{0}",
    "Message": "'(StepPayload)default(Scalar?)!' creates an unexecuted step in 'Composition'. 'Ok' treats the 'StepPayload' as data. Compose the step instead of returning it as data. See https://chillicream.com/docs/foam/diagnostics/foam205 or docs/diagnostics/foam205.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam205.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::Composition"
    }
  },
  {
    "Id": "FOAM205",
    "Title": "Step used as data",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (44,47)-(44,71)",
    "MessageFormat": "{0}",
    "Message": "'default(OptionalScalar?)' creates an unexecuted step in 'Composition'. 'Ok' treats the 'StepPayload?' as data. Compose the step instead of returning it as data. See https://chillicream.com/docs/foam/diagnostics/foam205 or docs/diagnostics/foam205.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam205.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::Composition"
    }
  },
  {
    "Id": "FOAM205",
    "Title": "Step used as data",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (45,53)-(45,63)",
    "MessageFormat": "{0}",
    "Message": "'(short?)Id' creates an unexecuted step in 'Composition'. 'Ok' treats the 'StepPayload' as data. Compose the step instead of returning it as data. See https://chillicream.com/docs/foam/diagnostics/foam205 or docs/diagnostics/foam205.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam205.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::Composition"
    }
  },
  {
    "Id": "FOAM205",
    "Title": "Step used as data",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (46,55)-(46,65)",
    "MessageFormat": "{0}",
    "Message": "'OptionalId' creates an unexecuted step in 'Composition'. 'Ok' treats the 'StepPayload' as data. Compose the step instead of returning it as data. See https://chillicream.com/docs/foam/diagnostics/foam205 or docs/diagnostics/foam205.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam205.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::Composition"
    }
  },
  {
    "Id": "FOAM205",
    "Title": "Step used as data",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (47,58)-(47,86)",
    "MessageFormat": "{0}",
    "Message": "'(int?)default(Intermediate?)' creates an unexecuted step in 'Composition'. 'Ok' treats the 'StepPayload' as data. Compose the step instead of returning it as data. See https://chillicream.com/docs/foam/diagnostics/foam205 or docs/diagnostics/foam205.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam205.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::Composition"
    }
  },
  {
    "Id": "FOAM205",
    "Title": "Step used as data",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (48,41)-(48,79)",
    "MessageFormat": "{0}",
    "Message": "'(StepPayload?)default(OptionalScalar?)' creates an unexecuted step in 'Composition'. 'Ok' treats the 'StepPayload?' as data. Compose the step instead of returning it as data. See https://chillicream.com/docs/foam/diagnostics/foam205 or docs/diagnostics/foam205.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam205.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::Composition"
    }
  },
  {
    "Id": "FOAM205",
    "Title": "Step used as data",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (58,35)-(58,53)",
    "MessageFormat": "{0}",
    "Message": "'new Scalar?(Value)' creates an unexecuted step in 'Leaf'. 'Ok' treats the 'StepPayload' as data. Compose the step instead of returning it as data. See https://chillicream.com/docs/foam/diagnostics/foam205 or docs/diagnostics/foam205.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam205.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::Leaf"
    }
  },
  {
    "Id": "FOAM205",
    "Title": "Step used as data",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (59,35)-(59,43)",
    "MessageFormat": "{0}",
    "Message": "'Optional' creates an unexecuted step in 'Leaf'. 'Ok' treats the 'StepPayload' as data. Compose the step instead of returning it as data. See https://chillicream.com/docs/foam/diagnostics/foam205 or docs/diagnostics/foam205.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam205.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::Leaf"
    }
  },
  {
    "Id": "FOAM205",
    "Title": "Step used as data",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (60,35)-(60,48)",
    "MessageFormat": "{0}",
    "Message": "'(string?)null' creates an unexecuted step in 'Leaf'. 'Ok' treats the 'StepPayload?' as data. Compose the step instead of returning it as data. See https://chillicream.com/docs/foam/diagnostics/foam205 or docs/diagnostics/foam205.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam205.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::Leaf"
    }
  },
  {
    "Id": "FOAM205",
    "Title": "Step used as data",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (61,35)-(61,65)",
    "MessageFormat": "{0}",
    "Message": "'(StepPayload)default(Scalar?)!' creates an unexecuted step in 'Leaf'. 'Ok' treats the 'StepPayload' as data. Compose the step instead of returning it as data. See https://chillicream.com/docs/foam/diagnostics/foam205 or docs/diagnostics/foam205.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam205.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::Leaf"
    }
  },
  {
    "Id": "FOAM205",
    "Title": "Step used as data",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (62,35)-(62,59)",
    "MessageFormat": "{0}",
    "Message": "'default(OptionalScalar?)' creates an unexecuted step in 'Leaf'. 'Ok' treats the 'StepPayload?' as data. Compose the step instead of returning it as data. See https://chillicream.com/docs/foam/diagnostics/foam205 or docs/diagnostics/foam205.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam205.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::Leaf"
    }
  },
  {
    "Id": "FOAM205",
    "Title": "Step used as data",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (63,35)-(63,45)",
    "MessageFormat": "{0}",
    "Message": "'(short?)Id' creates an unexecuted step in 'Leaf'. 'Ok' treats the 'StepPayload' as data. Compose the step instead of returning it as data. See https://chillicream.com/docs/foam/diagnostics/foam205 or docs/diagnostics/foam205.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam205.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::Leaf"
    }
  },
  {
    "Id": "FOAM205",
    "Title": "Step used as data",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (64,35)-(64,45)",
    "MessageFormat": "{0}",
    "Message": "'OptionalId' creates an unexecuted step in 'Leaf'. 'Ok' treats the 'StepPayload' as data. Compose the step instead of returning it as data. See https://chillicream.com/docs/foam/diagnostics/foam205 or docs/diagnostics/foam205.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam205.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::Leaf"
    }
  },
  {
    "Id": "FOAM205",
    "Title": "Step used as data",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (65,35)-(65,63)",
    "MessageFormat": "{0}",
    "Message": "'(int?)default(Intermediate?)' creates an unexecuted step in 'Leaf'. 'Ok' treats the 'StepPayload' as data. Compose the step instead of returning it as data. See https://chillicream.com/docs/foam/diagnostics/foam205 or docs/diagnostics/foam205.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam205.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::Leaf"
    }
  },
  {
    "Id": "FOAM205",
    "Title": "Step used as data",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (72,58)-(72,96)",
    "MessageFormat": "{0}",
    "Message": "'(StepPayload?)default(OptionalScalar?)' creates an unexecuted step in 'WidenedLeaf'. 'Ok' treats the 'StepPayload?' as data. Compose the step instead of returning it as data. See https://chillicream.com/docs/foam/diagnostics/foam205 or docs/diagnostics/foam205.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam205.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::WidenedLeaf"
    }
  }
]
```

## Output · Foam.Leaf.Leaf.g.cs

```csharp
// <auto-generated/>
#nullable enable
#nullable disable warnings
#pragma warning disable CS1591, CS0612, CS0618
public static partial class Steps
{
    [global::Foam.StepFactoryAttribute]
    public static Leaf Leaf(global::System.Int32 choice, global::Scalar value, global::Scalar? optional, global::System.Int16 id, global::System.Int16? optionalId)
        => new Leaf(choice, value, optional, id, optionalId);
}

[global::Foam.StepContractAttribute(IsSynchronous = true, CanReplace = true)]
partial record Leaf : global::Foam.IStep<global::StepPayload?, global::Foam.Never>, global::Foam.ITypedStep<global::StepPayload?, Leaf.Result>
{
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    [global::System.Runtime.CompilerServices.CompilerGenerated]
    public static implicit operator global::Foam.Result<global::StepPayload?>(Leaf step) => global::Foam.Flow.Ok((global::Foam.IStep<global::StepPayload?>)step);
    [global::System.Diagnostics.StackTraceHidden]
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    public global::System.Threading.Tasks.ValueTask<global::Foam.Result<global::StepPayload?>> RunAsync(global::Foam.StepContext context)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        return new(Execute());
    }
    public static global::Foam.StepReplacement Replace(global::System.Func<Leaf, global::Foam.StepContext, global::System.Threading.Tasks.ValueTask<Result>> replacement)
    {
        global::System.ArgumentNullException.ThrowIfNull(replacement);

        return new global::Foam.StepReplacement.For<Leaf, global::StepPayload?>(
            [global::System.Diagnostics.StackTraceHidden] async (step, context) => (await replacement(step, context).ConfigureAwait(false)).ToResult());
    }
    [global::System.Runtime.CompilerServices.Union]
    public readonly struct Result : Result.IUnionMembers, global::Foam.IStepResult<Result, global::StepPayload?>
    {
        private readonly byte _tag;
        private readonly global::StepPayload? _case1;

        private Result(global::StepPayload? value)
        {
            _case1 = value;
            _tag = 1;
        }

        object? IUnionMembers.Value => _tag switch
        {
            1 => _case1,
            _ => (object?)null,
        };
        bool IUnionMembers.HasValue => _tag != 0 && (_tag != 1 || _case1 is { });

        bool IUnionMembers.TryGetValue(out global::StepPayload? value)
        {
            var hasValue = _tag == 1 && _case1 is { };
            value = hasValue ? _case1 : default!;
            return hasValue;
        }

        public bool IsOk => _tag == 1;
        public global::StepPayload? Value => IsOk ? _case1 : throw new global::System.InvalidOperationException("The step failed. Read Error, or check IsOk first.");

        public bool TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::StepPayload? value)
        {
            value = IsOk ? _case1 : default!;
            return IsOk;
        }

        public global::Foam.Result<global::StepPayload?> ToResult() => _tag switch
        {
            1 => global::Foam.Flow.Ok<global::StepPayload?>(_case1),
            _ => throw new global::System.InvalidOperationException("The replacement returned no outcome."),
        };

        public static Result From(global::Foam.Result<global::StepPayload?> result)
        {
            if (result.IsOk) return new Result(result.Value);
            throw new global::System.InvalidOperationException($"Unexpected failure '{result.Error.Type}' in Leaf.");
        }

        public interface IUnionMembers
        {
            object? Value { get; }
            bool HasValue { get; }
            bool TryGetValue(out global::StepPayload? value);

            static Result Create(global::StepPayload? value) => new(value);
        }
    }
    public static global::Foam.Plan<global::Leaf, global::StepPayload?> Plan => __FoamPlanHolder.Plan;
    global::Foam.IPlan<global::StepPayload?> global::Foam.IStep<global::StepPayload?>.Plan => Plan;
    private static class __FoamPlanHolder
    {
        internal static readonly global::Foam.Plan<global::Leaf, global::StepPayload?> Plan = new(
            global::Foam.PlanNode.LeafAsync<global::Leaf, global::StepPayload?>(
                [global::System.Diagnostics.StackTraceHidden] static (ref global::Leaf owner, global::Foam.StepContext context) => owner.RunAsync(context),
                contract: global::Foam.CallContract.Empty, declaredErrors: [], location: new("Steps.cs", 57, 34), isSynchronous: true)) { IsRunByStepEntry = true, HasSynchronousEntry = true };
    }
}

```

## Output · Foam.Leaf.WidenedLeaf.g.cs

```csharp
// <auto-generated/>
#nullable enable
#nullable disable warnings
#pragma warning disable CS1591, CS0612, CS0618
public static partial class Steps
{
    [global::Foam.StepFactoryAttribute]
    public static WidenedLeaf WidenedLeaf()
        => new WidenedLeaf();
}

[global::Foam.StepContractAttribute(IsSynchronous = true, CanReplace = true)]
partial record WidenedLeaf : global::Foam.IStep<global::System.Object?, global::Foam.Never>, global::Foam.ITypedStep<global::System.Object?, WidenedLeaf.Result>
{
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    [global::System.Runtime.CompilerServices.CompilerGenerated]
    public static implicit operator global::Foam.Result<global::System.Object?>(WidenedLeaf step) => global::Foam.Flow.Ok((global::Foam.IStep<global::System.Object?>)step);
    [global::System.Diagnostics.StackTraceHidden]
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    public global::System.Threading.Tasks.ValueTask<global::Foam.Result<global::System.Object?>> RunAsync(global::Foam.StepContext context)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        return new(Execute());
    }
    public static global::Foam.StepReplacement Replace(global::System.Func<WidenedLeaf, global::Foam.StepContext, global::System.Threading.Tasks.ValueTask<Result>> replacement)
    {
        global::System.ArgumentNullException.ThrowIfNull(replacement);

        return new global::Foam.StepReplacement.For<WidenedLeaf, global::System.Object?>(
            [global::System.Diagnostics.StackTraceHidden] async (step, context) => (await replacement(step, context).ConfigureAwait(false)).ToResult());
    }
    [global::System.Runtime.CompilerServices.Union]
    public readonly struct Result : Result.IUnionMembers, global::Foam.IStepResult<Result, global::System.Object?>
    {
        private readonly byte _tag;
        private readonly object? _reference;

        private Result(object? value, byte tag)
        {
            _reference = value;
            _tag = tag == 1 || value is not null ? tag : default;
        }

        object? IUnionMembers.Value => _tag switch
        {
            1 => _reference,
            _ => (object?)null,
        };
        bool IUnionMembers.HasValue => _tag != 0 && (_tag != 1 || _reference is { });

        bool IUnionMembers.TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::System.Object? value)
        {
            var hasValue = _tag == 1 && _reference is { };
            value = hasValue ? (global::System.Object?)_reference! : default!;
            return hasValue;
        }

        public bool IsOk => _tag == 1;
        public global::System.Object? Value => IsOk ? (global::System.Object?)_reference! : throw new global::System.InvalidOperationException("The step failed. Read Error, or check IsOk first.");

        public bool TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::System.Object? value)
        {
            value = IsOk ? (global::System.Object?)_reference! : default!;
            return IsOk;
        }

        public global::Foam.Result<global::System.Object?> ToResult() => _tag switch
        {
            1 => global::Foam.Flow.Ok<global::System.Object?>((global::System.Object?)_reference!),
            _ => throw new global::System.InvalidOperationException("The replacement returned no outcome."),
        };

        public static Result From(global::Foam.Result<global::System.Object?> result)
        {
            if (result.IsOk) return new Result(result.Value, 1);
            throw new global::System.InvalidOperationException($"Unexpected failure '{result.Error.Type}' in WidenedLeaf.");
        }

        public interface IUnionMembers
        {
            object? Value { get; }
            bool HasValue { get; }
            bool TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::System.Object? value);

            static Result Create(global::System.Object? value) => new(value, 1);
        }
    }
    public static global::Foam.Plan<global::WidenedLeaf, global::System.Object?> Plan => __FoamPlanHolder.Plan;
    global::Foam.IPlan<global::System.Object?> global::Foam.IStep<global::System.Object?>.Plan => Plan;
    private static class __FoamPlanHolder
    {
        internal static readonly global::Foam.Plan<global::WidenedLeaf, global::System.Object?> Plan = new(
            global::Foam.PlanNode.LeafAsync<global::WidenedLeaf, global::System.Object?>(
                [global::System.Diagnostics.StackTraceHidden] static (ref global::WidenedLeaf owner, global::Foam.StepContext context) => owner.RunAsync(context),
                contract: global::Foam.CallContract.Empty, declaredErrors: [], location: new("Steps.cs", 73, 29), isSynchronous: true)) { IsRunByStepEntry = true, HasSynchronousEntry = true };
    }
}

```

## Output · Foam.PlanNodes.Composition.0.g.cs

```csharp
// <auto-generated/>
#nullable enable annotations
#nullable disable warnings
#pragma warning disable CS1591, CS1998, CS8019, CS0612, CS0618
using Foam;
using System.Threading.Tasks;
partial record Composition
{
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    [global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    public async global::System.Threading.Tasks.ValueTask<global::Foam.Result<(global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::System.Object?)>> RunAsync(global::Foam.StepContext context)
    {
        #line hidden
        context.CancellationToken.ThrowIfCancellationRequested();
        var populated = Execute_Ok_globalStepPayload();

        context.CancellationToken.ThrowIfCancellationRequested();
        var unknown = Execute_Ok_globalStepPayload2();

        context.CancellationToken.ThrowIfCancellationRequested();
        var reference = Execute_Ok_globalStepPayload3();

        context.CancellationToken.ThrowIfCancellationRequested();
        var required = Execute_Ok_globalStepPayload4();

        context.CancellationToken.ThrowIfCancellationRequested();
        var nullable = Execute_Ok_globalStepPayload5();

        context.CancellationToken.ThrowIfCancellationRequested();
        var convertedValue = Execute_Ok_globalStepPayload6();

        context.CancellationToken.ThrowIfCancellationRequested();
        var convertedUnknown = Execute_Ok_globalStepPayload7();

        context.CancellationToken.ThrowIfCancellationRequested();
        var convertedByOperator = Execute_Ok_globalStepPayload8();

        context.CancellationToken.ThrowIfCancellationRequested();
        var widened = Execute_Ok_Object();
        var value = Execute_Select_Object(populated, unknown, reference, required, nullable, convertedValue, convertedUnknown, convertedByOperator, widened);

        return global::Foam.Flow.Ok<(global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::System.Object?)>(value);
        #line default
    }
    private static class __FoamPlanHolder
    {
        internal static readonly global::Foam.ParameterNode<global::StepPayload?> Variable_populated = global::Foam.PlanNode.Parameter<global::StepPayload?>("populated", new global::Foam.SourceLocation("Steps.cs", 41, 9));
        internal static readonly global::Foam.ParameterNode<global::StepPayload?> Variable_unknown = global::Foam.PlanNode.Parameter<global::StepPayload?>("unknown", new global::Foam.SourceLocation("Steps.cs", 42, 9));
        internal static readonly global::Foam.ParameterNode<global::StepPayload?> Variable_reference = global::Foam.PlanNode.Parameter<global::StepPayload?>("reference", new global::Foam.SourceLocation("Steps.cs", 43, 9));
        internal static readonly global::Foam.ParameterNode<global::StepPayload?> Variable_required = global::Foam.PlanNode.Parameter<global::StepPayload?>("required", new global::Foam.SourceLocation("Steps.cs", 44, 9));
        internal static readonly global::Foam.ParameterNode<global::StepPayload?> Variable_nullable = global::Foam.PlanNode.Parameter<global::StepPayload?>("nullable", new global::Foam.SourceLocation("Steps.cs", 45, 9));
        internal static readonly global::Foam.ParameterNode<global::StepPayload?> Variable_convertedValue = global::Foam.PlanNode.Parameter<global::StepPayload?>("convertedValue", new global::Foam.SourceLocation("Steps.cs", 46, 9));
        internal static readonly global::Foam.ParameterNode<global::StepPayload?> Variable_convertedUnknown = global::Foam.PlanNode.Parameter<global::StepPayload?>("convertedUnknown", new global::Foam.SourceLocation("Steps.cs", 47, 9));
        internal static readonly global::Foam.ParameterNode<global::StepPayload?> Variable_convertedByOperator = global::Foam.PlanNode.Parameter<global::StepPayload?>("convertedByOperator", new global::Foam.SourceLocation("Steps.cs", 48, 9));
        internal static readonly global::Foam.ParameterNode<global::System.Object?> Variable_widened = global::Foam.PlanNode.Parameter<global::System.Object?>("widened", new global::Foam.SourceLocation("Steps.cs", 49, 9));
        internal static readonly global::Foam.Plan<Composition, (global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::System.Object?)> Plan = new(__FoamBuildNodes()) { IsRunByStepEntry = true };
    }
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    public static global::Foam.PlanNode<Composition, (global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::System.Object?)> __FoamSharedPlan => __FoamPlanHolder.Plan.Root;
    private static global::Foam.PlanNode<Composition, (global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::System.Object?)> __FoamBuildNodes()
    {
        var node0 = global::Foam.PlanNode.Ok<Composition, global::StepPayload?>([global::System.Diagnostics.StackTraceHidden] static (ref Composition self, global::Foam.Scope scope) => self.Execute_Ok_globalStepPayload(), new global::Foam.SourceLocation("Steps.cs", 41, 27));
        var node1 = global::Foam.PlanNode.Ok<Composition, global::StepPayload?>([global::System.Diagnostics.StackTraceHidden] static (ref Composition self, global::Foam.Scope scope) => self.Execute_Ok_globalStepPayload2(), new global::Foam.SourceLocation("Steps.cs", 42, 25));
        var node2 = global::Foam.PlanNode.Ok<Composition, global::StepPayload?>([global::System.Diagnostics.StackTraceHidden] static (ref Composition self, global::Foam.Scope scope) => self.Execute_Ok_globalStepPayload3(), new global::Foam.SourceLocation("Steps.cs", 43, 27));
        var node3 = global::Foam.PlanNode.Ok<Composition, global::StepPayload?>([global::System.Diagnostics.StackTraceHidden] static (ref Composition self, global::Foam.Scope scope) => self.Execute_Ok_globalStepPayload4(), new global::Foam.SourceLocation("Steps.cs", 44, 26));
        var node4 = global::Foam.PlanNode.Ok<Composition, global::StepPayload?>([global::System.Diagnostics.StackTraceHidden] static (ref Composition self, global::Foam.Scope scope) => self.Execute_Ok_globalStepPayload5(), new global::Foam.SourceLocation("Steps.cs", 45, 26));
        var node5 = global::Foam.PlanNode.Ok<Composition, global::StepPayload?>([global::System.Diagnostics.StackTraceHidden] static (ref Composition self, global::Foam.Scope scope) => self.Execute_Ok_globalStepPayload6(), new global::Foam.SourceLocation("Steps.cs", 46, 32));
        var node6 = global::Foam.PlanNode.Ok<Composition, global::StepPayload?>([global::System.Diagnostics.StackTraceHidden] static (ref Composition self, global::Foam.Scope scope) => self.Execute_Ok_globalStepPayload7(), new global::Foam.SourceLocation("Steps.cs", 47, 34));
        var node7 = global::Foam.PlanNode.Ok<Composition, global::StepPayload?>([global::System.Diagnostics.StackTraceHidden] static (ref Composition self, global::Foam.Scope scope) => self.Execute_Ok_globalStepPayload8(), new global::Foam.SourceLocation("Steps.cs", 48, 37));
        var node8 = global::Foam.PlanNode.Ok<Composition, global::System.Object?>([global::System.Diagnostics.StackTraceHidden] static (ref Composition self, global::Foam.Scope scope) => self.Execute_Ok_Object(), new global::Foam.SourceLocation("Steps.cs", 49, 25));
        var node9 = global::Foam.PlanNode.Ok<Composition, (global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::System.Object?)>([global::System.Diagnostics.StackTraceHidden] static (ref Composition self, global::Foam.Scope scope) => self.Execute_Select_Object(scope.Get(__FoamPlanHolder.Variable_populated), scope.Get(__FoamPlanHolder.Variable_unknown), scope.Get(__FoamPlanHolder.Variable_reference), scope.Get(__FoamPlanHolder.Variable_required), scope.Get(__FoamPlanHolder.Variable_nullable), scope.Get(__FoamPlanHolder.Variable_convertedValue), scope.Get(__FoamPlanHolder.Variable_convertedUnknown), scope.Get(__FoamPlanHolder.Variable_convertedByOperator), scope.Get(__FoamPlanHolder.Variable_widened)), new global::Foam.SourceLocation("Steps.cs", 50, 9), parametersRead: [__FoamPlanHolder.Variable_populated, __FoamPlanHolder.Variable_unknown, __FoamPlanHolder.Variable_reference, __FoamPlanHolder.Variable_required, __FoamPlanHolder.Variable_nullable, __FoamPlanHolder.Variable_convertedValue, __FoamPlanHolder.Variable_convertedUnknown, __FoamPlanHolder.Variable_convertedByOperator, __FoamPlanHolder.Variable_widened]);
        var node10 = global::Foam.PlanNode.Map(node8, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable_widened, node9, new global::Foam.SourceLocation("Steps.cs", 50, 9)), new global::Foam.SourceLocation("Steps.cs", 41, 9));
        var node11 = global::Foam.PlanNode.Then(node7, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable_convertedByOperator, node10, new global::Foam.SourceLocation("Steps.cs", 49, 9)), new global::Foam.SourceLocation("Steps.cs", 49, 9));
        var node12 = global::Foam.PlanNode.Then(node6, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable_convertedUnknown, node11, new global::Foam.SourceLocation("Steps.cs", 48, 9)), new global::Foam.SourceLocation("Steps.cs", 48, 9));
        var node13 = global::Foam.PlanNode.Then(node5, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable_convertedValue, node12, new global::Foam.SourceLocation("Steps.cs", 47, 9)), new global::Foam.SourceLocation("Steps.cs", 47, 9));
        var node14 = global::Foam.PlanNode.Then(node4, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable_nullable, node13, new global::Foam.SourceLocation("Steps.cs", 46, 9)), new global::Foam.SourceLocation("Steps.cs", 46, 9));
        var node15 = global::Foam.PlanNode.Then(node3, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable_required, node14, new global::Foam.SourceLocation("Steps.cs", 45, 9)), new global::Foam.SourceLocation("Steps.cs", 45, 9));
        var node16 = global::Foam.PlanNode.Then(node2, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable_reference, node15, new global::Foam.SourceLocation("Steps.cs", 44, 9)), new global::Foam.SourceLocation("Steps.cs", 44, 9));
        var node17 = global::Foam.PlanNode.Then(node1, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable_unknown, node16, new global::Foam.SourceLocation("Steps.cs", 43, 9)), new global::Foam.SourceLocation("Steps.cs", 43, 9));
        var node18 = global::Foam.PlanNode.Then(node0, global::Foam.PlanNode.Lambda(__FoamPlanHolder.Variable_populated, node17, new global::Foam.SourceLocation("Steps.cs", 42, 9)), new global::Foam.SourceLocation("Steps.cs", 42, 9));
        return node18.WithCompiledAsync([global::System.Diagnostics.StackTraceHidden] static (ref Composition self, global::Foam.StepContext context) => self.RunAsync(context));
    }
    private global::StepPayload? Execute_Ok_globalStepPayload()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (41,49)-(41,66) 9 "Steps.cs"
return ((new Scalar?(Value)))!;
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::StepPayload? Execute_Ok_globalStepPayload2()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (42,47)-(42,54) 9 "Steps.cs"
return ((Optional))!;
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::StepPayload? Execute_Ok_globalStepPayload3()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (43,49)-(43,61) 9 "Steps.cs"
return (((string?)null))!;
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::StepPayload? Execute_Ok_globalStepPayload4()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (44,48)-(44,77) 9 "Steps.cs"
return (((StepPayload)default(Scalar?)!))!;
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::StepPayload? Execute_Ok_globalStepPayload5()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (45,48)-(45,71) 9 "Steps.cs"
return ((default(OptionalScalar?)))!;
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::StepPayload? Execute_Ok_globalStepPayload6()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (46,54)-(46,63) 9 "Steps.cs"
return (((short?)Id))!;
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::StepPayload? Execute_Ok_globalStepPayload7()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (47,56)-(47,65) 9 "Steps.cs"
return ((OptionalId))!;
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::StepPayload? Execute_Ok_globalStepPayload8()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (48,59)-(48,86) 9 "Steps.cs"
return (((int?)default(Intermediate?)))!;
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private global::System.Object? Execute_Ok_Object()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (49,42)-(49,79) 9 "Steps.cs"
return (((StepPayload?)default(OptionalScalar?)))!;
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
    private (global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::System.Object?) Execute_Select_Object(global::StepPayload? populated, global::StepPayload? unknown, global::StepPayload? reference, global::StepPayload? required, global::StepPayload? nullable, global::StepPayload? convertedValue, global::StepPayload? convertedUnknown, global::StepPayload? convertedByOperator, global::System.Object? widened)
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (50,16)-(51,75) 9 "Steps.cs"
return (((populated, unknown, reference, required, nullable,
            convertedValue, convertedUnknown, convertedByOperator, widened)))!;
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
}

```

## Output · Foam.Root.Composition.g.cs

```csharp
// <auto-generated/>
#nullable enable
#nullable disable warnings
#pragma warning disable CS1591, CS0612, CS0618
public static partial class Steps
{
    [global::Foam.StepFactoryAttribute]
    public static Composition Composition(global::Scalar value, global::Scalar? optional, global::System.Int16 id, global::System.Int16? optionalId)
        => new Composition(value, optional, id, optionalId);
}

[global::Foam.StepContractAttribute]
partial record Composition : global::Foam.IStep<(global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::System.Object?), global::Foam.Never>, global::Foam.ITypedStep<(global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::System.Object?), Composition.Result>
{
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    [global::System.Runtime.CompilerServices.CompilerGenerated]
    public static implicit operator global::Foam.Result<(global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::System.Object?)>(Composition step) => global::Foam.Flow.Ok((global::Foam.IStep<(global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::System.Object?)>)step);
    public static global::Foam.StepReplacement Replace(global::System.Func<Composition, global::Foam.StepContext, global::System.Threading.Tasks.ValueTask<Result>> replacement)
    {
        global::System.ArgumentNullException.ThrowIfNull(replacement);

        return new global::Foam.StepReplacement.For<Composition, (global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::System.Object?)>(
            [global::System.Diagnostics.StackTraceHidden] async (step, context) => (await replacement(step, context).ConfigureAwait(false)).ToResult());
    }
    [global::System.Runtime.CompilerServices.Union]
    public readonly struct Result : Result.IUnionMembers, global::Foam.IStepResult<Result, (global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::System.Object?)>
    {
        private readonly byte _tag;
        private readonly (global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::System.Object?) _case1;

        private Result((global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::System.Object?) value)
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

        bool IUnionMembers.TryGetValue(out (global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::System.Object?) value)
        {
            value = _tag == 1 ? _case1 : default!;
            return _tag == 1;
        }

        public bool IsOk => _tag == 1;
        public (global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::System.Object?) Value => IsOk ? _case1 : throw new global::System.InvalidOperationException("The step failed. Read Error, or check IsOk first.");

        public bool TryGetValue(out (global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::System.Object?) value)
        {
            value = IsOk ? _case1 : default!;
            return IsOk;
        }

        public global::Foam.Result<(global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::System.Object?)> ToResult() => _tag switch
        {
            1 => global::Foam.Flow.Ok<(global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::System.Object?)>(_case1),
            _ => throw new global::System.InvalidOperationException("The replacement returned no outcome."),
        };

        public static Result From(global::Foam.Result<(global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::System.Object?)> result)
        {
            if (result.IsOk) return new Result(result.Value);
            throw new global::System.InvalidOperationException($"Unexpected failure '{result.Error.Type}' in Composition.");
        }

        public interface IUnionMembers
        {
            object Value { get; }
            bool HasValue { get; }
            bool TryGetValue(out (global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::System.Object?) value);

            static Result Create((global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::System.Object?) value) => new(value);
        }
    }
    public static global::Foam.Plan<global::Composition, (global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::System.Object?)> Plan => __FoamPlanHolder.Plan;
    global::Foam.IPlan<(global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::System.Object?)> global::Foam.IStep<(global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::StepPayload?, global::System.Object?)>.Plan => Plan;
}

```
