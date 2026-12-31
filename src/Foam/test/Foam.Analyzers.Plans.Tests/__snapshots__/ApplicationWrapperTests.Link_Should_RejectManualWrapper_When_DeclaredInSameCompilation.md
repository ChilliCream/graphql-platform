# Link_Should_RejectManualWrapper_When_DeclaredInSameCompilation

## Input · PrepareRead.cs

```csharp
using System.Collections.Generic;
using Foam;

namespace Application;

public static partial class S
{
    [Step]
    public sealed partial record PrepareRead(List<string> Calls)
    {
        private Result<Unit> Execute()
        {
            Calls.Add("prepare");
            return Flow.Ok();
        }
    }
}
```

## Input · ReadBusy.cs

```csharp
namespace Application;

public sealed record ReadBusy;
```

## Input · ReadValue.cs

```csharp
using System.Collections.Generic;
using System.Threading.Tasks;
using Foam;
using static Foam.Flow;

namespace Application;

public static partial class S
{
    [Step]
    public sealed partial record ReadValue(List<string> Calls, Task Ready, int BusyReads, bool IsMissing)
    {
        private int _visits;

        private async ValueTask<Result<int>> Execute()
        {
            var visit = ++_visits;
            Calls.Add("read " + visit);
            if (visit == 2)
            {
                await Ready;
            }

            if (visit <= BusyReads)
            {
                return Error(new ReadBusy());
            }

            return IsMissing ? Error(new ReadingMissing()) : Ok(42);
        }
    }
}
```

## Input · ReadingLibrary.Steps.cs

```csharp
using Foam;

namespace ReadingLibrary;

public static class Steps
{
    [StepFactory]
    public static TryAgain<T, TError> TryAgain<T, TError>(IStep<T> work) => new(work);
}
```

## Input · ReadingMissing.cs

```csharp
namespace Application;

public sealed record ReadingMissing;
```

## Input · Steps.cs

```csharp
using System.Collections.Generic;
using System.Threading.Tasks;
using Foam;

namespace Application;

[Step]
public sealed partial record ReadReport(List<string> Calls, Task Ready, int BusyReads, bool IsMissing)
{
    private IStep<int> Execute()
        => ReadingLibrary.Steps.TryAgain<int, ReadBusy>(
            S.PrepareRead(Calls).Then(S.ReadValue(Calls, Ready, BusyReads, IsMissing)));
}
```

## Input · TryAgain.cs

```csharp
using System.Threading.Tasks;
using Foam;

namespace ReadingLibrary;

[StepContract([], [], [], [], preservesChild: true)]
public sealed record TryAgain<T, TError>(IStep<T> Work) : IStep<T>
{
    private static readonly Plan<TryAgain<T, TError>, T> s_plan = new(
        PlanNode.LeafAsync<TryAgain<T, TError>, T>(
            static (ref step, context) => step.Execute(context),
            CallContract.Empty,
            []));

    IPlan<T> IStep<T>.Plan => s_plan;

    private async ValueTask<Result<T>> Execute(StepContext context)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        var result = await context.InvokeAsync(Work);
        if (result.IsOk || result.Error.Type != typeof(TError))
        {
            return result;
        }

        context.CancellationToken.ThrowIfCancellationRequested();
        return await context.InvokeAsync(Work);
    }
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
    "Location": "Steps.cs: (10,11)-(11,87)",
    "MessageFormat": "{0}",
    "Message": "'Application.ReadReport' cannot compose 'ReadingLibrary.Steps.TryAgain<int, ReadBusy>(S.PrepareRead(Calls).Then(S.ReadValue(Calls, Ready, BusyReads, IsMissing)))'. 'InvocationExpression' has no plan node for this use. Move the work into a leaf returning a value or a 'Result<T>'. Compose that leaf at this site. Do not cast the expression to 'IStep<T>' to hide its shape. See https://chillicream.com/docs/foam/diagnostics/foam201 or docs/diagnostics/foam201.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam201.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "Application.ReadReport"
    }
  },
  {
    "Id": "FOAM206",
    "Title": "Unexpected operation binding",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (10,11)-(10,55)",
    "MessageFormat": "{0}",
    "Message": "'ReadingLibrary.Steps.TryAgain<int, ReadBusy>(S.PrepareRead(Calls).Then(S.ReadValue(Calls, Ready, BusyReads, IsMissing)))' in 'global::Application.ReadReport' binds to the wrong operation. C# selects 'ReadingLibrary.Steps.TryAgain<int, Application.ReadBusy>(Foam.IStep<int>)', not 'Foam operation TryAgain'. Qualify the intended target. See https://chillicream.com/docs/foam/diagnostics/foam206 or docs/diagnostics/foam206.md in the Foam package.",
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
      "foam.step": "global::Application.ReadReport"
    }
  }
]
```

## Output · Foam.Leaf.Application.S.PrepareRead.g.cs

```csharp
// <auto-generated/>
#nullable enable
#nullable disable warnings
#pragma warning disable CS1591, CS0612, CS0618
namespace Application
{
    public static partial class SExtensions
    {
        extension(global::Application.S)
        {
            [global::Foam.StepFactoryAttribute]
            public static global::Application.S.PrepareRead PrepareRead(global::System.Collections.Generic.List<global::System.String> calls)
                => new global::Application.S.PrepareRead(calls);
        }
    }

    partial class S
    {
        [global::Foam.StepContractAttribute(IsSynchronous = true, CanReplace = true)]
        partial record PrepareRead : global::Foam.IStep<global::Foam.Unit, global::Foam.Never>, global::Foam.ITypedStep<global::Foam.Unit, PrepareRead.Result>
        {
            [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
            [global::System.Runtime.CompilerServices.CompilerGenerated]
            public static implicit operator global::Foam.Result<global::Foam.Unit>(PrepareRead step) => global::Foam.Flow.Ok((global::Foam.IStep<global::Foam.Unit>)step);
            [global::System.Diagnostics.StackTraceHidden]
            [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
            public global::System.Threading.Tasks.ValueTask<global::Foam.Result<global::Foam.Unit>> RunAsync(global::Foam.StepContext context)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                return new(Execute());
            }
            public static global::Foam.StepReplacement Replace(global::System.Func<PrepareRead, global::Foam.StepContext, global::System.Threading.Tasks.ValueTask<Result>> replacement)
            {
                global::System.ArgumentNullException.ThrowIfNull(replacement);

                return new global::Foam.StepReplacement.For<PrepareRead, global::Foam.Unit>(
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
                    throw new global::System.InvalidOperationException($"Unexpected failure '{result.Error.Type}' in Application.S.PrepareRead.");
                }

                public interface IUnionMembers
                {
                    object Value { get; }
                    bool HasValue { get; }
                    bool TryGetValue(out global::Foam.Unit value);

                    static Result Create(global::Foam.Unit value) => new(value);
                }
            }
            public static global::Foam.Plan<global::Application.S.PrepareRead, global::Foam.Unit> Plan => __FoamPlanHolder.Plan;
            global::Foam.IPlan<global::Foam.Unit> global::Foam.IStep<global::Foam.Unit>.Plan => Plan;
            private static class __FoamPlanHolder
            {
                internal static readonly global::Foam.Plan<global::Application.S.PrepareRead, global::Foam.Unit> Plan = new(
                    global::Foam.PlanNode.LeafAsync<global::Application.S.PrepareRead, global::Foam.Unit>(
                        [global::System.Diagnostics.StackTraceHidden] static (ref global::Application.S.PrepareRead owner, global::Foam.StepContext context) => owner.RunAsync(context),
                        contract: global::Foam.CallContract.Empty, declaredErrors: [], location: new("PrepareRead.cs", 11, 30), isSynchronous: true)) { IsRunByStepEntry = true, HasSynchronousEntry = true };
            }
        }
    }
}

```

## Output · Foam.Leaf.Application.S.ReadValue.g.cs

```csharp
// <auto-generated/>
#nullable enable
#nullable disable warnings
#pragma warning disable CS1591, CS0612, CS0618
namespace Application
{
    public static partial class SExtensions
    {
        extension(global::Application.S)
        {
            [global::Foam.StepFactoryAttribute]
            public static global::Application.S.ReadValue ReadValue(global::System.Collections.Generic.List<global::System.String> calls, global::System.Threading.Tasks.Task ready, global::System.Int32 busyReads, global::System.Boolean isMissing)
                => new global::Application.S.ReadValue(calls, ready, busyReads, isMissing);
        }
    }

    partial class S
    {
        [global::Foam.StepContractAttribute(typeof(global::Application.ReadBusy), typeof(global::Application.ReadingMissing), CanReplace = true)]
        partial record ReadValue : global::Foam.IStep<global::System.Int32, ReadValue.Error>, global::Foam.ITypedStep<global::System.Int32, ReadValue.Result>
        {
            [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
            [global::System.Runtime.CompilerServices.CompilerGenerated]
            public static implicit operator global::Foam.Result<global::System.Int32>(ReadValue step) => global::Foam.Flow.Ok((global::Foam.IStep<global::System.Int32>)step);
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
                    2 => _reference,
                    _ => null,
                };
                bool IUnionMembers.HasValue => _tag != 0;

                bool IUnionMembers.TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Application.ReadBusy value)
                {
                    if (_reference is global::Application.ReadBusy reference)
                    {
                        value = reference;
                        return true;
                    }
                    value = default!;
                    return false;
                }

                bool IUnionMembers.TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Application.ReadingMissing value)
                {
                    if (_reference is global::Application.ReadingMissing reference)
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
                    bool TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Application.ReadBusy value);
                    bool TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Application.ReadingMissing value);

                    static Error Create(global::Application.ReadBusy value) => new(value, 1);
                    static Error Create(global::Application.ReadingMissing value) => new(value, 2);
                }
            }
            [global::System.Diagnostics.StackTraceHidden]
            [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
            public global::System.Threading.Tasks.ValueTask<global::Foam.Result<global::System.Int32>> RunAsync(global::Foam.StepContext context)
                => context.Runtime.RunAsync(Plan, this, context);
            public static global::Foam.StepReplacement Replace(global::System.Func<ReadValue, global::Foam.StepContext, global::System.Threading.Tasks.ValueTask<Result>> replacement)
            {
                global::System.ArgumentNullException.ThrowIfNull(replacement);

                return new global::Foam.StepReplacement.For<ReadValue, global::System.Int32>(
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
                    3 => _reference,
                    _ => (object?)null,
                };
                bool IUnionMembers.HasValue => _tag != 0;

                bool IUnionMembers.TryGetValue(out global::System.Int32 value)
                {
                    value = _tag == 1 ? _case1 : default!;
                    return _tag == 1;
                }

                bool IUnionMembers.TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Application.ReadBusy value)
                {
                    if (_tag != 1 && _reference is global::Application.ReadBusy reference)
                    {
                        value = reference;
                        return true;
                    }
                    value = default!;
                    return false;
                }

                bool IUnionMembers.TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Application.ReadingMissing value)
                {
                    if (_tag != 1 && _reference is global::Application.ReadingMissing reference)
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

                public global::Application.S.ReadValue.Error Error
                {
                    get
                    {
                        if (_tag == 2) return (global::Application.ReadBusy)_reference!;
                        if (_tag == 3) return (global::Application.ReadingMissing)_reference!;
                        return default;
                    }
                }

                public bool TryGetError(out global::Application.S.ReadValue.Error error)
                {
                    error = Error;
                    return _tag > 1;
                }

                public global::Foam.Result<global::System.Int32> ToResult() => _tag switch
                {
                    1 => global::Foam.Flow.Ok<global::System.Int32>(_case1),
                    2 => global::Foam.Flow.Error((global::Application.ReadBusy)_reference!),
                    3 => global::Foam.Flow.Error((global::Application.ReadingMissing)_reference!),
                    _ => throw new global::System.InvalidOperationException("The replacement returned no outcome."),
                };

                public static Result From(global::Foam.Result<global::System.Int32> result)
                {
                    if (result.IsOk) return new Result(result.Value);
                    var failure = result.Error;
                    if (failure.Type == typeof(global::Application.ReadBusy)) return new Result((global::Application.ReadBusy)failure.Value, 2);
                    if (failure.Type == typeof(global::Application.ReadingMissing)) return new Result((global::Application.ReadingMissing)failure.Value, 3);
                    throw new global::System.InvalidOperationException($"Unexpected failure '{result.Error.Type}' in Application.S.ReadValue.");
                }

                public interface IUnionMembers
                {
                    object Value { get; }
                    bool HasValue { get; }
                    bool TryGetValue(out global::System.Int32 value);
                    bool TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Application.ReadBusy value);
                    bool TryGetValue([global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::Application.ReadingMissing value);

                    static Result Create(global::System.Int32 value) => new(value);
                    static Result Create(global::Application.ReadBusy value) => new(value, 2);
                    static Result Create(global::Application.ReadingMissing value) => new(value, 3);
                }
            }
            public static global::Foam.Plan<global::Application.S.ReadValue, global::System.Int32> Plan => __FoamPlanHolder.Plan;
            global::Foam.IPlan<global::System.Int32> global::Foam.IStep<global::System.Int32>.Plan => Plan;
            private static class __FoamPlanHolder
            {
                internal static readonly global::Foam.Plan<global::Application.S.ReadValue, global::System.Int32> Plan = new(
                    global::Foam.PlanNode.LeafAsync<global::Application.S.ReadValue, global::System.Int32>(
                        [global::System.Diagnostics.StackTraceHidden] static (ref global::Application.S.ReadValue owner, global::Foam.StepContext context) =>
                        {
                            context.CancellationToken.ThrowIfCancellationRequested();
                            return __FoamExecute(ref owner, context);
                        },
                        contract: global::Foam.CallContract.Empty, declaredErrors: [typeof(global::Application.ReadBusy), typeof(global::Application.ReadingMissing)], location: new("ReadValue.cs", 15, 46)));
            }
            [global::System.Diagnostics.StackTraceHidden]
            private static global::System.Threading.Tasks.ValueTask<global::Foam.Result<global::System.Int32>> __FoamExecute(ref global::Application.S.ReadValue owner, global::Foam.StepContext context) => owner.Execute();
        }
    }
}

```

## Output · Foam.RejectedPlan.Application.ReadReport.0.g.cs

```csharp
// <auto-generated/>
#nullable enable
#nullable disable warnings
#pragma warning disable CS0612, CS0618
namespace Application;
partial record ReadReport
{
    [global::System.Diagnostics.StackTraceHidden]
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    public global::System.Threading.Tasks.ValueTask<global::Foam.Result<global::System.Int32>> RunAsync(global::Foam.StepContext context)
        => context.Runtime.RunAsync(Plan, this, context);
    private static class __FoamPlanHolder
    {
        internal static global::Foam.Plan<ReadReport, global::System.Int32> Plan
            => throw new global::System.InvalidOperationException("The composition has no executable plan.");
    }
}

```

## Output · Foam.Root.Application.ReadReport.g.cs

```csharp
// <auto-generated/>
#nullable enable
#nullable disable warnings
#pragma warning disable CS1591, CS0612, CS0618
namespace Application
{
    public static partial class Steps
    {
        [global::Foam.StepFactoryAttribute]
        public static ReadReport ReadReport(global::System.Collections.Generic.List<global::System.String> calls, global::System.Threading.Tasks.Task ready, global::System.Int32 busyReads, global::System.Boolean isMissing)
            => new ReadReport(calls, ready, busyReads, isMissing);
    }

    [global::Foam.StepContractAttribute]
    partial record ReadReport : global::Foam.IStep<global::System.Int32, global::Foam.Never>, global::Foam.ITypedStep<global::System.Int32, ReadReport.Result>
    {
        [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
        [global::System.Runtime.CompilerServices.CompilerGenerated]
        public static implicit operator global::Foam.Result<global::System.Int32>(ReadReport step) => global::Foam.Flow.Ok((global::Foam.IStep<global::System.Int32>)step);
        public static global::Foam.StepReplacement Replace(global::System.Func<ReadReport, global::Foam.StepContext, global::System.Threading.Tasks.ValueTask<Result>> replacement)
        {
            global::System.ArgumentNullException.ThrowIfNull(replacement);

            return new global::Foam.StepReplacement.For<ReadReport, global::System.Int32>(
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
                throw new global::System.InvalidOperationException($"Unexpected failure '{result.Error.Type}' in Application.ReadReport.");
            }

            public interface IUnionMembers
            {
                object Value { get; }
                bool HasValue { get; }
                bool TryGetValue(out global::System.Int32 value);

                static Result Create(global::System.Int32 value) => new(value);
            }
        }
        public static global::Foam.Plan<global::Application.ReadReport, global::System.Int32> Plan => __FoamPlanHolder.Plan;
        global::Foam.IPlan<global::System.Int32> global::Foam.IStep<global::System.Int32>.Plan => Plan;
    }
}

```
