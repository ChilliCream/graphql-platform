# Inspect and rewrite runtime plans

> **Experimental.** The plan model (plan nodes, `PlanVisitor`, `Plan.Rewrite`) is not part of the supported alpha API. It can change in any release. Code that uses it has to be recompiled against each new version and may have to change.

A generated step's static `Plan` property exposes the immutable tree that runs the step. Start at `Plan.Root`; you don't need to create a request or supply services just to inspect the tree. Executable nodes are typed on the request and the result, not on the shape of the surrounding scope. Nodes expose `NodeType`, `Type`, and a source `Location` when available. Create nodes with the public static factories on `PlanNode`.

## Node types

| Node                  | What it represents                                                                                                                                                                                                                            |
| --------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `CallNode`            | A step factory and its `ParametersRead`, optional `Contract`, and `DeclaredErrors`. A composition call also links the callee's shared tree through `Plan`.                                                                                    |
| `InvokeNode`          | A deferred `IStep<T>` that runs its visible `Child` when a wrapper invokes it.                                                                                                                                                                |
| `ThenNode`            | Run `Continuation` with a successful `Source` value and return its result.                                                                                                                                                                    |
| `DoNode`              | Run `Action` with a successful `Source` value. Keep the source value on success or propagate the action's failure.                                                                                                                            |
| `MapNode`             | Transform the successful `Source` value through `Selector`.                                                                                                                                                                                   |
| `ForEachNode`         | Enumerate `Source` and run the `Body` lambda for each item in order. The node collects results; the `Unit` form discards the collection.                                                                                                      |
| `ParallelForEachNode` | Run the `Body` lambda for each item of `Source` with overlapping execution, at most `MaxDegreeOfParallelism` at once. The node is always asynchronous and collects results in source order; if `CollectResults` is false, its value is empty. |
| `WhenAllNode`         | Run two to four branches (`First`, `Second`, and so on) in the caller’s scope. The node is always asynchronous and returns a tuple on success.                                                                                                |
| `ValidateNode`        | Run all `Branches` in written order in the caller’s scope. It returns a tuple on success, or a `ValidationFailed` with the errors of the branches that failed.                                                                                |
| `OrElseNode`          | On failure from `Source`, use `Handler` to choose a step or pass on the original failure. Success bypasses the handler.                                                                                                                       |
| `OkNode`              | Produce a success value, computed from a function or another node when needed.                                                                                                                                                                |
| `FailNode`            | Produce a declared `Failure`.                                                                                                                                                                                                                 |
| `FinallyNode`         | Run `Cleanup` after `Body`, including on failure or exception.                                                                                                                                                                                |
| `UsingNode`           | Run `Body` after successful `Acquire`, then run `Release`.                                                                                                                                                                                    |
| `ProvideNode`         | Supply a scoped `Resource` to `Body` without taking ownership of its lifetime.                                                                                                                                                                |
| `LambdaNode`          | A `Parameter` and its `Body`. Running a continuation adds the argument to its scope.                                                                                                                                                          |
| `ParameterNode`       | A named, typed value introduced by a continuation.                                                                                                                                                                                            |
| `ConditionalNode`     | Run `IfTrue` or `IfFalse` according to `Test`.                                                                                                                                                                                                |
| `SwitchNode`          | Choose a matching case for `Value`, or `DefaultBody` if none matches.                                                                                                                                                                         |

## Inspect with a visitor

Derive from `PlanVisitor` and override a protected `VisitXxx` method. Read the node's data, then return the base method's result to continue traversing. The default visitor descends into linked plans and stops at a node already active on the current path. Visiting a tree inspects its structure, not which branches will run for a particular request.

## Compiled methods

The immutable plan and its generated method complement each other. The plan describes the work as a tree you can inspect and rewrite. A compiled method implements the same work for a whole subtree and checks cancellation before each step. If a node carries a compiled method, the runtime runs that method instead of walking the subtree. Foam checks declared reads for unbound variables when it creates a `Plan`, not when it attaches a compiled method. Running a bare node with a compiled method through `PlanNode.RunAsync` does not perform that check.

A rewrite leaves the original plan alone and copies only the changed path up to the root. A composition's compiled method is attached to its root, not to its inner nodes. When a composition root is copied, the copy loses that method and the runtime walks its tree. Untouched linked compositions keep their own compiled methods. A visitor that changes nothing keeps every method.

Foam does not generate a compiled method for a composition written outside a `[Step]` declaration. The runtime walks standalone method chains and nodes built by hand unless they carry an attached method. Use these forms for tests and small experiments. The runtime also walks a generated composition when its plan has no compiled method. For example, this happens when the composition provides a resource of a nullable type.

`plan.ToText()` from `Foam.Testing` marks nodes that carry methods with `(compiled)`. See the [same plan before and after a rewrite](architecture.md#compare-a-plan-before-and-after-a-rewrite). To test only the walk, use `plan.WithoutCompiledMethods()`. It returns a copy with methods removed, including those on linked plans.

## Observe steps with listeners

[Observe steps with a listener](https://chillicream.com/docs/foam/observing-steps#write-a-listener) has a complete program and the rules for a listener. Derive from `StepListener` and pass it to the runtime with `new StepRuntime(listener)`, or add it with `services.AddFoam().AddDiagnosticEventListener<T>()`. `CanHandle` selects the calls to observe. `Execute` starts a scope for one execution, `StepError` and `StepCanceled` report the outcome inside it, and the runtime disposes the scope when the step has ended.

A listener does not change the plan. A compiled method and a walk both look up each call in one table of the runtime. The table holds what runs in place of the call: the listeners that selected it, around the step or around the function that a [test supplies instead](https://chillicream.com/docs/foam/testing#replace-a-step). `CanHandle` is asked when a call first runs, and the answer is kept.

Only runs through the runtime are observed, such as a `StepExecutor` run and `context.InvokeAsync`. A step whose `RunAsync` your own code calls is not observed. If that step is a composition, its calls are observed, without a location until the runtime itself has run the composition. The runtime then asks `CanHandle` about these calls again. Code that runs a bare `PlanNode` may not be observed.

Observing a generated step does not change its result, its exceptions or the `AsyncLocal<T>` values that steps read. A hand-written step can differ:

- An observed hand-written step that runs through its own `RunAsync` or its own `IPlan<T>`, writes an `AsyncLocal<T>` value and returns a task that is not complete loses that write: the next step does not read it. Observing does not change the writes of a step that completes at once, unless the application suppressed the flow of the execution context.
- An observed hand-written step can end differently when it fails: what its entry throws right away arrives through the task, and a task that faults with an `OperationCanceledException`, at once or later, ends canceled.

## Rewrite a plan

Pass a visitor to `plan.Rewrite(visitor)` to create a new plan. Return new nodes from your overrides and use `Update` to keep unchanged children and metadata. The default visitor shares unchanged nodes and copies only the changed path, including paths through linked plans. A replacement must have the right request and result types. You can move a node without rebuilding it if its variables are still bound at the new position and the change preserves the intended execution order.

`VisitForEach` traverses the source and item body; `VisitParallelForEach` traverses the source, the limit and the item body; `VisitWhenAll` and `VisitValidate` traverse each branch in written order. A rewrite may turn a `ForEachNode` into `PlanNode.ParallelForEach` only if the items are independent of each other and the caller can accept [the outcome rules of the loop](https://chillicream.com/docs/foam/composition/when-all#parallelforeach). A rewrite can group sequential calls with `PlanNode.WhenAll` if neither call needs the other’s result, both can run concurrently, and the caller can accept [WhenAll’s outcome rules](https://chillicream.com/docs/foam/composition/when-all#whenall). Foam does not parallelize calls automatically.

Scope functions and call factories read variables by identity with `scope.Get(variable)`. Supply the identities they read in `parametersRead` when constructing nodes by hand; generated nodes supply this list automatically. Constructing a `Plan`, including through `Rewrite` or `Replace`, throws `InvalidOperationException` if a declared read has no enclosing lambda binding. The exception names the variable and the node that reads it, with their source locations when known. Two variables with the same name do not share a binding.

Plan construction does not check reads inside handwritten nodes unless their `parametersRead` list includes those reads.

Every concrete callee, including one made concrete by a rewrite, receives the caller's scope. The enclosing plan must bind its declared reads. Lazy shared callees and marked recursive links start with an empty scope; validation does not resolve those links. Rewriting does not change the callee's static plan or the generated `step.RunAsync(context)` method. That entry is the compiled method of the composition, if it has one.

Use `PlanNode.Call(create, plan, ...)` with a concrete plan to link that exact callee and check its declared reads against the caller's bindings. Use the function overload for an ordinary shared, lazy callee. Build a recursive link with `PlanNode.CallRecursive(create, getPlan, ...)`. The recursive callee starts with an empty scope. To replace only a composition call's factory and its declared reads, use `call.Update(create, parametersRead)`; it keeps the link without resolving it. Undeclared reads in handwritten scope functions and factories aren't checked when the plan is built and can fail at run time.

A replacement in a recursive plan applies at every level: the rewritten recursive links lead back to the rewritten nodes. If a custom `VisitCall` override follows the callee itself, it must use `VisitLinkedPlan` to track those links. Following the callee with `VisitAndConvert` instead changes only the first level. The default `VisitCall` already uses `VisitLinkedPlan`.

Keep the rewritten plan for reuse and pass it to `StepRuntime.Default.RunAsync(plan, request, context)` for each run.

`StepRuntime.RunAsync`, `PlanNode.RunAsync`, and generated composition `RunAsync` methods report execution exceptions through the returned task, even when execution never suspends. A thrown `OperationCanceledException` produces a canceled task. When a leaf's own `RunAsync` task is returned directly, it keeps its original status: a task that the leaf faulted with an `OperationCanceledException` stays faulted. Null plan, request, or node arguments throw `ArgumentNullException` directly from the entry point.

`RunAsync` restores the caller's ambient context, such as `AsyncLocal<T>.Value`, even if the plan completes synchronously. Within a composition, a step sees what the synchronous steps before it wrote. This includes the parts of an operator: the body and the release of `Using` see what the acquire step wrote, the cleanup of `Finally` sees what the body wrote, and the step after the operator sees all of it. `Using`, `Finally` and `Provide` keep these writes to themselves when one of their parts calls an asynchronous step or a wrapper or contains `WhenAll` or `ParallelForEach`, when `Using` disposes its resource instead of calling a release step, or when `Provide` translates a cancellation. Such a part also keeps its writes from the next part. The branches of `WhenAll` and the items of `ParallelForEach` never see each other's writes. A nested composition restores the ambient context when it returns, so what its steps write does not reach the step after it. A step that a composition gets as an argument keeps its writes to itself as well, even if it is synchronous: in `Around<T>(IStep<T> Next)` with `Next.Do(_ => Look())`, called as `Around(LoadProject())`, `Look` does not see what `LoadProject` wrote.

The generated `RunAsync` of a synchronous leaf is not an `async` method. If you call it yourself, its exception is thrown directly and its `AsyncLocal<T>` writes reach your code. Pass the step to `context.InvokeAsync(step)` instead: the exception then arrives through the task, and your ambient context stays as it was.

### Worked example: replace the second call

This console example increments `4` twice. The first rewrite doubles only the second call's input; the second rewrite doubles at both calls.

```csharp
using System;
using Foam;
using static Foam.Flow;
using static Steps;

var original = IncrementTwice.Plan;
var calls = new CountCalls();
calls.Visit(original.Root);
Console.WriteLine($"Calls: {calls.Count}");

// The outer Then prepares the first operand. Its continuation runs the two calls.
var prepared = (ThenNode<IncrementTwice, Increment, int>)original.Root;
var sequence = (ThenNode<IncrementTwice, int, int>)prepared.Continuation.Body;
var second = sequence.Continuation.Body;
var input = sequence.Continuation.Parameter;
var doubled = PlanNode.CallAsync<IncrementTwice, DoubleNumber, int>(
    (ref _, scope) => DoubleNumber(scope.Get(input)),
    [input],
    location: second.Location);

var oneCall = original.Replace(second, doubled);
var allCalls = original.ReplaceAsync<Increment, DoubleNumber, int>(static step => DoubleNumber(step.Value));

var request = IncrementTwice(4);
Console.WriteLine($"Original: {(await StepRuntime.Default.RunAsync(original, request, default)).Value}");
Console.WriteLine($"One call replaced: {(await StepRuntime.Default.RunAsync(oneCall, request, default)).Value}");
Console.WriteLine($"Both calls replaced: {(await StepRuntime.Default.RunAsync(allCalls, request, default)).Value}");

[Step]
public readonly partial record struct Increment(int Value)
{
    private Result<int> Execute() => Ok(Value + 1);
}

[Step]
public readonly partial record struct DoubleNumber(int Value)
{
    private Result<int> Execute() => Ok(Value * 2);
}

[Step]
public sealed partial record IncrementTwice(int Value)
{
    private IStep<int> Execute() => Increment(Value).Then(value => Increment(value));
}

sealed class CountCalls : PlanVisitor
{
    public int Count { get; private set; }

    protected override PlanNode VisitCall<TRoot, TStep, TResult>(
        CallNode<TRoot, TStep, TResult> node)
    {
        Count++;
        return base.VisitCall(node);
    }
}
```

```text
Calls: 2
Original: 6
One call replaced: 10
Both calls replaced: 16
```

`Replace(node, replacement)` compares references, not node contents. Take the target from the version you are rewriting. If multiple branches or linked plans share the same node instance, this overload replaces each occurrence the visitor reaches. If it does not find the target, it throws `ArgumentException`. It also rejects direct replacement of a variable: to change a variable identity, rewrite the lambda and its readers together.

`ReplaceAsync<TStep, TReplacement, TValue>` matches the exact step type on the call node, not the runtime type of the step that its factory returns. Foam keeps each matching call's location and parameter reads. It does not copy the original step's contract or declared errors onto the replacement. To supply replacement metadata, construct the call directly with `PlanNode.Call` or `PlanNode.CallAsync` and use node replacement or a custom visitor.

Foam treats each replacement as a step that may suspend. To replace a step in a test without rewriting the plan, use the [generated `Replace` method](https://chillicream.com/docs/foam/testing#replace-a-step).

The converter runs only when execution reaches the matching call. It receives the step made by the authored factory for that request, including arguments read from the scope. The original and rewritten versions can run concurrently. The rewritten plan shares the converter across its runs, so any mutable state captured by the converter or a node factory must be safe to share.

## Run a typed leaf

A generated leaf also exposes a plan. Its root is a single `CallNode`. Pass the leaf's plan and the concrete request to `StepRuntime.Default.RunAsync`. The runtime accepts the concrete request type; you do not need to convert it to `IStep<T>` first.
