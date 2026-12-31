# Analyze_Should_ReportForeignOperations_When_TypedFromUsesAnExtensionCast

## Input · Steps.cs

```csharp
using Foam;
using Number = System.Int32;
using static Foam.Flow;

public static partial class S
{
    [Step]
    internal readonly partial record struct Read(int Value)
    {
        private Result<int> Execute() => Ok(Value);
    }

    [Step]
    internal readonly partial record struct Check(int Value)
    {
        private Result<Unit> Execute() => Ok();
    }
}

internal static class QueryExtensions
{
    public static IStep<T> Cast<T>(this IStep<int> source)
        => source.Map(static value => (T)(object)value);
}

[Step]
internal sealed partial record First(bool ChooseFirst)
{
    private IStep<int> Execute()
        => ChooseFirst
            ? (from Number value in S.Read(11)
               where S.Check(value)
               select value)
            : (from value in S.Read(22).Map(static value => value)
               where S.Check(value)
               select value);
}

[Step]
internal sealed partial record Subsequent(bool ChooseFirst)
{
    private IStep<int> Execute()
        => ChooseFirst
            ? (from start in S.Read(10)
               from Number value in S.Read(start + 1)
               where S.Check(value)
               select value)
            : (from start in S.Read(20)
               from value in S.Read(start + 2).Map(static value => value)
               where S.Check(value)
               select value);
}
```

## Diagnostics

```json
[
  {
    "Id": "FOAM201",
    "Title": "Unrecognized plan construct",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (30,15)-(32,27)",
    "MessageFormat": "{0}",
    "Message": "'First' cannot compose 'from Number value in S.Read(11) where S.Check(value) select value'. 'QueryExpression' has no plan node for this use. Move the work into a leaf returning a value or a 'Result<T>'. Compose that leaf at this site. Do not cast the expression to 'IStep<T>' to hide its shape. See https://chillicream.com/docs/foam/diagnostics/foam201 or docs/diagnostics/foam201.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.composition": "First",
      "foam.docs": "docs/diagnostics/foam201.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.planNodeRejection": "unsupported Sequence/Query",
      "foam.step": "First"
    }
  },
  {
    "Id": "FOAM206",
    "Title": "Unexpected operation binding",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (30,15)-(30,19)",
    "MessageFormat": "{0}",
    "Message": "'from Number value in S.Read(11)' in 'global::First' binds to the wrong operation. C# selects 'Foam.IStep<int>.Cast<int>()', not 'Foam query operation Cast'. Qualify the intended target. See https://chillicream.com/docs/foam/diagnostics/foam206 or docs/diagnostics/foam206.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam206.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::First"
    }
  },
  {
    "Id": "FOAM201",
    "Title": "Unrecognized plan construct",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (43,15)-(46,27)",
    "MessageFormat": "{0}",
    "Message": "'Subsequent' cannot compose 'from start in S.Read(10) from Number value in S.Read(start + 1) where S.Check(value) select value'. 'QueryExpression' has no plan node for this use. Move the work into a leaf returning a value or a 'Result<T>'. Compose that leaf at this site. Do not cast the expression to 'IStep<T>' to hide its shape. See https://chillicream.com/docs/foam/diagnostics/foam201 or docs/diagnostics/foam201.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.composition": "Subsequent",
      "foam.docs": "docs/diagnostics/foam201.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.planNodeRejection": "unsupported Sequence/Query",
      "foam.step": "Subsequent"
    }
  },
  {
    "Id": "FOAM206",
    "Title": "Unexpected operation binding",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (44,15)-(44,19)",
    "MessageFormat": "{0}",
    "Message": "'from Number value in S.Read(start + 1)' in 'global::Subsequent' binds to the wrong operation. C# selects 'Foam.IStep<int>.Cast<int>()', not 'Foam query operation Cast'. Qualify the intended target. See https://chillicream.com/docs/foam/diagnostics/foam206 or docs/diagnostics/foam206.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam206.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::Subsequent"
    }
  }
]
```

## Output · Foam.Leaf.S.Check.g.cs

```csharp
// <auto-generated/>
#nullable enable
#nullable disable warnings
#pragma warning disable CS1591, CS0612, CS0618
public static partial class SExtensions
{
    extension(global::S)
    {
        [global::Foam.StepFactoryAttribute]
        internal static global::S.Check Check(global::System.Int32 value)
            => new global::S.Check(value);
    }
}

partial class S
{
    [global::Foam.StepContractAttribute(IsSynchronous = true, CanReplace = true)]
    partial record struct Check : global::Foam.IStep<global::Foam.Unit, global::Foam.Never>, global::Foam.ITypedStep<global::Foam.Unit, Check.Result>
    {
        [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
        [global::System.Runtime.CompilerServices.CompilerGenerated]
        public static implicit operator global::Foam.Result<global::Foam.Unit>(Check step) => global::Foam.Flow.Ok((global::Foam.IStep<global::Foam.Unit>)step);
        [global::System.Diagnostics.StackTraceHidden]
        [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
        public global::System.Threading.Tasks.ValueTask<global::Foam.Result<global::Foam.Unit>> RunAsync(global::Foam.StepContext context)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            return new(Execute());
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
            private readonly global::Foam.Unit _case1;

            private Result(global::Foam.Unit value)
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

            bool IUnionMembers.TryGetValue(out global::Foam.Unit value)
            {
                value = _tag == 1 ? _case1 : default!;
                return _tag == 1;
            }

            public bool IsOk => _tag == 1;
            public global::Foam.Unit Value => IsOk ? _case1 : throw new global::System.InvalidOperationException("The step failed. Read Error, or check IsOk first.");

            public bool TryGetValue(out global::Foam.Unit value)
            {
                value = IsOk ? _case1 : default!;
                return IsOk;
            }

            public global::Foam.Result<global::Foam.Unit> ToResult() => _tag switch
            {
                1 => global::Foam.Flow.Ok<global::Foam.Unit>(_case1),
                _ => throw new global::System.InvalidOperationException("The replacement returned no outcome."),
            };

            public static Result From(global::Foam.Result<global::Foam.Unit> result)
            {
                if (result.IsOk) return new Result(result.Value);
                throw new global::System.InvalidOperationException($"Unexpected failure '{result.Error.Type}' in S.Check.");
            }

            public interface IUnionMembers
            {
                object Value { get; }
                bool HasValue { get; }
                bool TryGetValue(out global::Foam.Unit value);

                static Result Create(global::Foam.Unit value) => new(value);
            }
        }
        public static global::Foam.Plan<global::S.Check, global::Foam.Unit> Plan => __FoamPlanHolder.Plan;
        global::Foam.IPlan<global::Foam.Unit> global::Foam.IStep<global::Foam.Unit>.Plan => Plan;
        private static class __FoamPlanHolder
        {
            internal static readonly global::Foam.Plan<global::S.Check, global::Foam.Unit> Plan = new(
                global::Foam.PlanNode.LeafAsync<global::S.Check, global::Foam.Unit>(
                    [global::System.Diagnostics.StackTraceHidden] static (ref global::S.Check owner, global::Foam.StepContext context) => owner.RunAsync(context),
                    contract: global::Foam.CallContract.Empty, declaredErrors: [], location: new("Steps.cs", 16, 30), isSynchronous: true)) { IsRunByStepEntry = true, HasSynchronousEntry = true };
        }
    }
}

```

## Output · Foam.Leaf.S.Read.g.cs

```csharp
// <auto-generated/>
#nullable enable
#nullable disable warnings
#pragma warning disable CS1591, CS0612, CS0618
public static partial class SExtensions
{
    extension(global::S)
    {
        [global::Foam.StepFactoryAttribute]
        internal static global::S.Read Read(global::System.Int32 value)
            => new global::S.Read(value);
    }
}

partial class S
{
    [global::Foam.StepContractAttribute(IsSynchronous = true, CanReplace = true)]
    partial record struct Read : global::Foam.IStep<global::System.Int32, global::Foam.Never>, global::Foam.ITypedStep<global::System.Int32, Read.Result>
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
                throw new global::System.InvalidOperationException($"Unexpected failure '{result.Error.Type}' in S.Read.");
            }

            public interface IUnionMembers
            {
                object Value { get; }
                bool HasValue { get; }
                bool TryGetValue(out global::System.Int32 value);

                static Result Create(global::System.Int32 value) => new(value);
            }
        }
        public static global::Foam.Plan<global::S.Read, global::System.Int32> Plan => __FoamPlanHolder.Plan;
        global::Foam.IPlan<global::System.Int32> global::Foam.IStep<global::System.Int32>.Plan => Plan;
        private static class __FoamPlanHolder
        {
            internal static readonly global::Foam.Plan<global::S.Read, global::System.Int32> Plan = new(
                global::Foam.PlanNode.LeafAsync<global::S.Read, global::System.Int32>(
                    [global::System.Diagnostics.StackTraceHidden] static (ref global::S.Read owner, global::Foam.StepContext context) => owner.RunAsync(context),
                    contract: global::Foam.CallContract.Empty, declaredErrors: [], location: new("Steps.cs", 10, 29), isSynchronous: true)) { IsRunByStepEntry = true, HasSynchronousEntry = true };
        }
    }
}

```

## Output · Foam.RejectedPlan.First.0.g.cs

```csharp
// <auto-generated/>
#nullable enable
#nullable disable warnings
#pragma warning disable CS0612, CS0618
partial record First
{
    [global::System.Diagnostics.StackTraceHidden]
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    public global::System.Threading.Tasks.ValueTask<global::Foam.Result<global::System.Int32>> RunAsync(global::Foam.StepContext context)
        => context.Runtime.RunAsync(Plan, this, context);
    private static class __FoamPlanHolder
    {
        internal static global::Foam.Plan<First, global::System.Int32> Plan
            => throw new global::System.InvalidOperationException("The composition has no executable plan.");
    }
}

```

## Output · Foam.RejectedPlan.Subsequent.0.g.cs

```csharp
// <auto-generated/>
#nullable enable
#nullable disable warnings
#pragma warning disable CS0612, CS0618
partial record Subsequent
{
    [global::System.Diagnostics.StackTraceHidden]
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    public global::System.Threading.Tasks.ValueTask<global::Foam.Result<global::System.Int32>> RunAsync(global::Foam.StepContext context)
        => context.Runtime.RunAsync(Plan, this, context);
    private static class __FoamPlanHolder
    {
        internal static global::Foam.Plan<Subsequent, global::System.Int32> Plan
            => throw new global::System.InvalidOperationException("The composition has no executable plan.");
    }
}

```

## Output · Foam.Root.First.g.cs

```csharp
// <auto-generated/>
#nullable enable
#nullable disable warnings
#pragma warning disable CS1591, CS0612, CS0618
public static partial class Steps
{
    [global::Foam.StepFactoryAttribute]
    internal static First First(global::System.Boolean chooseFirst)
        => new First(chooseFirst);
}

[global::Foam.StepContractAttribute]
partial record First : global::Foam.IStep<global::System.Int32, global::Foam.Never>, global::Foam.ITypedStep<global::System.Int32, First.Result>
{
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    [global::System.Runtime.CompilerServices.CompilerGenerated]
    public static implicit operator global::Foam.Result<global::System.Int32>(First step) => global::Foam.Flow.Ok((global::Foam.IStep<global::System.Int32>)step);
    public static global::Foam.StepReplacement Replace(global::System.Func<First, global::Foam.StepContext, global::System.Threading.Tasks.ValueTask<Result>> replacement)
    {
        global::System.ArgumentNullException.ThrowIfNull(replacement);

        return new global::Foam.StepReplacement.For<First, global::System.Int32>(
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
            throw new global::System.InvalidOperationException($"Unexpected failure '{result.Error.Type}' in First.");
        }

        public interface IUnionMembers
        {
            object Value { get; }
            bool HasValue { get; }
            bool TryGetValue(out global::System.Int32 value);

            static Result Create(global::System.Int32 value) => new(value);
        }
    }
    public static global::Foam.Plan<global::First, global::System.Int32> Plan => __FoamPlanHolder.Plan;
    global::Foam.IPlan<global::System.Int32> global::Foam.IStep<global::System.Int32>.Plan => Plan;
}

```

## Output · Foam.Root.Subsequent.g.cs

```csharp
// <auto-generated/>
#nullable enable
#nullable disable warnings
#pragma warning disable CS1591, CS0612, CS0618
public static partial class Steps
{
    [global::Foam.StepFactoryAttribute]
    internal static Subsequent Subsequent(global::System.Boolean chooseFirst)
        => new Subsequent(chooseFirst);
}

[global::Foam.StepContractAttribute]
partial record Subsequent : global::Foam.IStep<global::System.Int32, global::Foam.Never>, global::Foam.ITypedStep<global::System.Int32, Subsequent.Result>
{
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    [global::System.Runtime.CompilerServices.CompilerGenerated]
    public static implicit operator global::Foam.Result<global::System.Int32>(Subsequent step) => global::Foam.Flow.Ok((global::Foam.IStep<global::System.Int32>)step);
    public static global::Foam.StepReplacement Replace(global::System.Func<Subsequent, global::Foam.StepContext, global::System.Threading.Tasks.ValueTask<Result>> replacement)
    {
        global::System.ArgumentNullException.ThrowIfNull(replacement);

        return new global::Foam.StepReplacement.For<Subsequent, global::System.Int32>(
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
            throw new global::System.InvalidOperationException($"Unexpected failure '{result.Error.Type}' in Subsequent.");
        }

        public interface IUnionMembers
        {
            object Value { get; }
            bool HasValue { get; }
            bool TryGetValue(out global::System.Int32 value);

            static Result Create(global::System.Int32 value) => new(value);
        }
    }
    public static global::Foam.Plan<global::Subsequent, global::System.Int32> Plan => __FoamPlanHolder.Plan;
    global::Foam.IPlan<global::System.Int32> global::Foam.IStep<global::System.Int32>.Plan => Plan;
}

```
