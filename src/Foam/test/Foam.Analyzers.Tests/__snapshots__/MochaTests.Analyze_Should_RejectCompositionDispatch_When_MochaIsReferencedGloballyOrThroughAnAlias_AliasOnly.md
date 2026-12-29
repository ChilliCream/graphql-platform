# Analyze_Should_RejectCompositionDispatch_When_MochaIsReferencedGloballyOrThroughAnAlias

## Input · Steps.cs

```csharp
extern alias RealMocha;
using Foam;
using System.Threading;
using System.Threading.Tasks;
using Contracts = RealMocha::Mocha.Mediator;

public sealed record Request : Contracts.IQuery<int>;

public static class Bridge
{
    public static Contracts.ISender Sender => throw new System.NotSupportedException();
    public static Contracts.ISender? OptionalSender => Sender;
    public static Contracts.IQueryHandler<Request, int> Handler => new Handler();
    public static Handler Overriding => new();
    public static Helper Unrelated => new();
}

public class BaseHandler : Contracts.IQueryHandler<Request, int>
{
    public virtual ValueTask<int> HandleAsync(Request query, CancellationToken cancellationToken) => new(7);
}

public sealed class Handler : BaseHandler
{
    public override ValueTask<int> HandleAsync(Request query, CancellationToken cancellationToken)
        => new(9);
}

public sealed class Helper
{
    public ValueTask<int> QueryAsync(
        Contracts.IQuery<int> query, CancellationToken cancellationToken = default)
        => new(11);
}

[Step]
public sealed partial record Read
{
    private IStep<bool> Execute() => Flow.Ok(
        Bridge.Sender.QueryAsync(new Request()).IsCompleted &&
        Bridge.OptionalSender?.QueryAsync(new Request()).IsCompleted == true &&
        Bridge.Handler.HandleAsync(new Request(), default).IsCompleted &&
        Bridge.Overriding.HandleAsync(new Request(), default).IsCompleted &&
        Bridge.Unrelated.QueryAsync(new Request()).IsCompleted);
}

[Step]
public sealed partial record Leaf
{
    private Result<bool> Execute() => Flow.Ok(Bridge.Sender.QueryAsync(new Request()).IsCompleted);
}
```

## Diagnostics

```json
[
  {
    "Id": "FOAM207",
    "Title": "Direct execution inside composition",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (39,8)-(39,32)",
    "MessageFormat": "{0}",
    "Message": "'Read' executes 'Bridge.Sender.QueryAsync(new Request())' directly. 'Mocha.Mediator.ISender.QueryAsync<int>(Mocha.Mediator.IQuery<int>, System.Threading.CancellationToken)' runs work while Execute builds the plan. Replace the direct execution with a composed call. Move imperative work into a leaf. Do not wrap the execution call in Ok. See https://chillicream.com/docs/foam/diagnostics/foam207 or docs/diagnostics/foam207.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam207.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::Read"
    }
  },
  {
    "Id": "FOAM207",
    "Title": "Direct execution inside composition",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (40,30)-(40,41)",
    "MessageFormat": "{0}",
    "Message": "'Read' executes '.QueryAsync(new Request())' directly. 'Mocha.Mediator.ISender.QueryAsync<int>(Mocha.Mediator.IQuery<int>, System.Threading.CancellationToken)' runs work while Execute builds the plan. Replace the direct execution with a composed call. Move imperative work into a leaf. Do not wrap the execution call in Ok. See https://chillicream.com/docs/foam/diagnostics/foam207 or docs/diagnostics/foam207.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam207.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::Read"
    }
  },
  {
    "Id": "FOAM207",
    "Title": "Direct execution inside composition",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (41,8)-(41,34)",
    "MessageFormat": "{0}",
    "Message": "'Read' executes 'Bridge.Handler.HandleAsync(new Request(), default)' directly. 'Mocha.Mediator.IQueryHandler<Request, int>.HandleAsync(Request, System.Threading.CancellationToken)' runs work while Execute builds the plan. Replace the direct execution with a composed call. Move imperative work into a leaf. Do not wrap the execution call in Ok. See https://chillicream.com/docs/foam/diagnostics/foam207 or docs/diagnostics/foam207.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam207.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::Read"
    }
  },
  {
    "Id": "FOAM207",
    "Title": "Direct execution inside composition",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (42,8)-(42,37)",
    "MessageFormat": "{0}",
    "Message": "'Read' executes 'Bridge.Overriding.HandleAsync(new Request(), default)' directly. 'Handler.HandleAsync(Request, System.Threading.CancellationToken)' runs work while Execute builds the plan. Replace the direct execution with a composed call. Move imperative work into a leaf. Do not wrap the execution call in Ok. See https://chillicream.com/docs/foam/diagnostics/foam207 or docs/diagnostics/foam207.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam207.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::Read"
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
    public static Leaf Leaf()
        => new Leaf();
}

[global::Foam.StepContractAttribute(IsSynchronous = true, CanReplace = true)]
partial record Leaf : global::Foam.IStep<global::System.Boolean, global::Foam.Never>, global::Foam.ITypedStep<global::System.Boolean, Leaf.Result>
{
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    [global::System.Runtime.CompilerServices.CompilerGenerated]
    public static implicit operator global::Foam.Result<global::System.Boolean>(Leaf step) => global::Foam.Flow.Ok((global::Foam.IStep<global::System.Boolean>)step);
    [global::System.Diagnostics.StackTraceHidden]
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    public global::System.Threading.Tasks.ValueTask<global::Foam.Result<global::System.Boolean>> RunAsync(global::Foam.StepContext context)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        return new(Execute());
    }
    public static global::Foam.StepReplacement Replace(global::System.Func<Leaf, global::Foam.StepContext, global::System.Threading.Tasks.ValueTask<Result>> replacement)
    {
        global::System.ArgumentNullException.ThrowIfNull(replacement);

        return new global::Foam.StepReplacement.For<Leaf, global::System.Boolean>(
            [global::System.Diagnostics.StackTraceHidden] async (step, context) => (await replacement(step, context).ConfigureAwait(false)).ToResult());
    }
    [global::System.Runtime.CompilerServices.Union]
    public readonly struct Result : Result.IUnionMembers, global::Foam.IStepResult<Result, global::System.Boolean>
    {
        private readonly byte _tag;
        private readonly global::System.Boolean _case1;

        private Result(global::System.Boolean value)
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

        bool IUnionMembers.TryGetValue(out global::System.Boolean value)
        {
            value = _tag == 1 ? _case1 : default!;
            return _tag == 1;
        }

        public bool IsOk => _tag == 1;
        public global::System.Boolean Value => IsOk ? _case1 : throw new global::System.InvalidOperationException("The step failed. Read Error, or check IsOk first.");

        public bool TryGetValue(out global::System.Boolean value)
        {
            value = IsOk ? _case1 : default!;
            return IsOk;
        }

        public global::Foam.Result<global::System.Boolean> ToResult() => _tag switch
        {
            1 => global::Foam.Flow.Ok<global::System.Boolean>(_case1),
            _ => throw new global::System.InvalidOperationException("The replacement returned no outcome."),
        };

        public static Result From(global::Foam.Result<global::System.Boolean> result)
        {
            if (result.IsOk) return new Result(result.Value);
            throw new global::System.InvalidOperationException($"Unexpected failure '{result.Error.Type}' in Leaf.");
        }

        public interface IUnionMembers
        {
            object Value { get; }
            bool HasValue { get; }
            bool TryGetValue(out global::System.Boolean value);

            static Result Create(global::System.Boolean value) => new(value);
        }
    }
    public static global::Foam.Plan<global::Leaf, global::System.Boolean> Plan => __FoamPlanHolder.Plan;
    global::Foam.IPlan<global::System.Boolean> global::Foam.IStep<global::System.Boolean>.Plan => Plan;
    private static class __FoamPlanHolder
    {
        internal static readonly global::Foam.Plan<global::Leaf, global::System.Boolean> Plan = new(
            global::Foam.PlanNode.LeafAsync<global::Leaf, global::System.Boolean>(
                [global::System.Diagnostics.StackTraceHidden] static (ref global::Leaf owner, global::Foam.StepContext context) => owner.RunAsync(context),
                contract: global::Foam.CallContract.Empty, declaredErrors: [], location: new("Steps.cs", 50, 26), isSynchronous: true)) { IsRunByStepEntry = true, HasSynchronousEntry = true };
    }
}

```

## Output · Foam.PlanNodes.Read.0.g.cs

```csharp
// <auto-generated/>
#nullable enable annotations
#nullable disable warnings
#pragma warning disable CS1591, CS1998, CS8019, CS0612, CS0618
extern alias RealMocha;
using Foam;
using System.Threading;
using System.Threading.Tasks;
using Contracts = RealMocha::Mocha.Mediator;
partial record Read
{
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    [global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    public async global::System.Threading.Tasks.ValueTask<global::Foam.Result<global::System.Boolean>> RunAsync(global::Foam.StepContext context)
    {
        #line hidden
        context.CancellationToken.ThrowIfCancellationRequested();
        var value = Execute_Ok_Boolean();

        return global::Foam.Flow.Ok<global::System.Boolean>(value);
        #line default
    }
    private static class __FoamPlanHolder
    {
        internal static readonly global::Foam.Plan<Read, global::System.Boolean> Plan = new(__FoamBuildNodes()) { IsRunByStepEntry = true };
    }
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    public static global::Foam.PlanNode<Read, global::System.Boolean> __FoamSharedPlan => __FoamPlanHolder.Plan.Root;
    private static global::Foam.PlanNode<Read, global::System.Boolean> __FoamBuildNodes()
    {
        var node0 = global::Foam.PlanNode.Ok<Read, global::System.Boolean>([global::System.Diagnostics.StackTraceHidden] static (ref Read self, global::Foam.Scope scope) => self.Execute_Ok_Boolean(), new global::Foam.SourceLocation("Steps.cs", 39, 38));
        return node0.WithCompiledAsync([global::System.Diagnostics.StackTraceHidden] static (ref Read self, global::Foam.StepContext context) => self.RunAsync(context));
    }
    private global::System.Boolean Execute_Ok_Boolean()
{
#pragma warning restore CS0612, CS0618
#nullable enable warnings
#line (40,9)-(44,62) 9 "Steps.cs"
return ((Bridge.Sender.QueryAsync(new Request()).IsCompleted &&
        Bridge.OptionalSender?.QueryAsync(new Request()).IsCompleted == true &&
        Bridge.Handler.HandleAsync(new Request(), default).IsCompleted &&
        Bridge.Overriding.HandleAsync(new Request(), default).IsCompleted &&
        Bridge.Unrelated.QueryAsync(new Request()).IsCompleted))!;
#line default
#nullable disable warnings
#pragma warning disable CS0612, CS0618
}
}

```

## Output · Foam.Root.Read.g.cs

```csharp
// <auto-generated/>
#nullable enable
#nullable disable warnings
#pragma warning disable CS1591, CS0612, CS0618
public static partial class Steps
{
    [global::Foam.StepFactoryAttribute]
    public static Read Read()
        => new Read();
}

[global::Foam.StepContractAttribute]
partial record Read : global::Foam.IStep<global::System.Boolean, global::Foam.Never>, global::Foam.ITypedStep<global::System.Boolean, Read.Result>
{
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    [global::System.Runtime.CompilerServices.CompilerGenerated]
    public static implicit operator global::Foam.Result<global::System.Boolean>(Read step) => global::Foam.Flow.Ok((global::Foam.IStep<global::System.Boolean>)step);
    public static global::Foam.StepReplacement Replace(global::System.Func<Read, global::Foam.StepContext, global::System.Threading.Tasks.ValueTask<Result>> replacement)
    {
        global::System.ArgumentNullException.ThrowIfNull(replacement);

        return new global::Foam.StepReplacement.For<Read, global::System.Boolean>(
            [global::System.Diagnostics.StackTraceHidden] async (step, context) => (await replacement(step, context).ConfigureAwait(false)).ToResult());
    }
    [global::System.Runtime.CompilerServices.Union]
    public readonly struct Result : Result.IUnionMembers, global::Foam.IStepResult<Result, global::System.Boolean>
    {
        private readonly byte _tag;
        private readonly global::System.Boolean _case1;

        private Result(global::System.Boolean value)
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

        bool IUnionMembers.TryGetValue(out global::System.Boolean value)
        {
            value = _tag == 1 ? _case1 : default!;
            return _tag == 1;
        }

        public bool IsOk => _tag == 1;
        public global::System.Boolean Value => IsOk ? _case1 : throw new global::System.InvalidOperationException("The step failed. Read Error, or check IsOk first.");

        public bool TryGetValue(out global::System.Boolean value)
        {
            value = IsOk ? _case1 : default!;
            return IsOk;
        }

        public global::Foam.Result<global::System.Boolean> ToResult() => _tag switch
        {
            1 => global::Foam.Flow.Ok<global::System.Boolean>(_case1),
            _ => throw new global::System.InvalidOperationException("The replacement returned no outcome."),
        };

        public static Result From(global::Foam.Result<global::System.Boolean> result)
        {
            if (result.IsOk) return new Result(result.Value);
            throw new global::System.InvalidOperationException($"Unexpected failure '{result.Error.Type}' in Read.");
        }

        public interface IUnionMembers
        {
            object Value { get; }
            bool HasValue { get; }
            bool TryGetValue(out global::System.Boolean value);

            static Result Create(global::System.Boolean value) => new(value);
        }
    }
    public static global::Foam.Plan<global::Read, global::System.Boolean> Plan => __FoamPlanHolder.Plan;
    global::Foam.IPlan<global::System.Boolean> global::Foam.IStep<global::System.Boolean>.Plan => Plan;
}

```

## Mocha.Mediator.Abstractions reference alias

```text
RealMocha
```
