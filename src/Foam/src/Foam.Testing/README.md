# Foam.Testing

To run a function instead of a step in a test, you do not need this package: every generated step has a `Replace` method, see [Replace a step in a test](../../docs/testing.md) (`docs/testing.md` in the `Foam` package). The composition then still runs its generated method.

Use `Foam.Testing` in test projects to rewrite or inspect a Foam plan without changing its shared definition. A rewritten composition walks its plan instead of running its generated method. Direct plan rewrites and direct plan runs are [experimental](../../docs/runtime-plans.md) (`docs/runtime-plans.md` in the `Foam` package).
For example, if your steps live in `YourNamespace` and a `Load` call declares `Missing`, inject that error and run the rewritten plan with `StepRuntime`:

```csharp
using Foam;
using Foam.Testing;
using YourNamespace;
using static YourNamespace.Steps;

var plan = YourNamespace.Lookup.Plan.FailStep(StepSelector.OfType<Load>(), new Missing(42));
var result = await StepRuntime.Default.RunAsync(plan, Lookup(42), default);
```

- `FailStep` injects a declared error. `ReplaceStep` substitutes a success value and checks its type against the call's result type when rewriting, even for potential runtime matches.
- `StepSelector.OfType<TStep>()` matches an exact static step type at rewrite time. If a call's static type can hold the selected concrete type, but is not that exact type, the rewrite checks the created instance's exact runtime type before applying the change. For example, generated compositions call async steps through `IStep<TResult>`. `FailStep` checks the declared error only when a runtime match is reached. A nonmatching instance runs normally. A call guarded by a runtime-type selector checks cancellation again after its factory runs. If the caller cancels during construction, the guarded call is cancelled even though the unrewritten plan would run the nonmatching instance. If no instance matches, the run proceeds without applying the change to those calls. Assert the result or inspect the call log so a test does not pass without reaching its target.
- A predicate over `CallSite` runs only at rewrite time. `CallSite.StepType` is the node's static generic type, not the constructed step's type. The rewrite throws if there is neither a static match nor a call that could match by type at runtime. After an opaque rewrite, predicates see the calls inside the guard rather than the original node: the guarded call reads a synthetic `step` parameter, and an unlinked call uses `IStep<TResult>` as its static type.
- `RecordCalls(out var log)` records the constructed step's runtime type (the static type if the instance is null) and the constructed step instance in `log.Calls`, in input construction order. Reference inputs are not cloned. Apply selection before recording: recording adapts synchronous leaves, and recording first can log an opaque step when the guard constructs it, even if it then fails or replaces the call without executing it. Recording after suspension also logs the gate call.
- `SuspendStep(selector, out var gate)` pauses calls before execution. Run the plan asynchronously and await `gate.Entered` with a timeout; it does not complete if no matching call is reached. Call `gate.Release()` to let all arrivals proceed. Canceling a run cancels its wait without opening the gate for other runs.
- `ToText()` prints the tree for snapshots, showing the static step type of each call. It expands linked plans but marks recursive links instead of following them indefinitely.

When recording or step selection rebuilds a call without changing its callee, a shared plan link stays shared and a concrete plan link stays concrete. A rewritten callee is linked directly to its new plan so it can still read variables bound by its caller.

Rewritten recursive links lead back to the rewritten plan, so the change applies at every level without changing the original plan.
Recording and runtime type selection send unlinked calls through the runtime, which runs the plan the step exposes. A generated step's plan runs through its own `RunAsync`. Use `PlanNode.CallAsync` for handwritten
leaves; the generator's `LeafAsync` factory does not expose its authored callback to visitors.

To assert on Foam compiler diagnostics, install the separate `Foam.Testing.Compilation` package. `Foam.Testing` does not depend on Roslyn.

## Compare compiled methods and nodes

`PlanParity.CompareAsync(plan, createProbe)` runs the original plan and then runs it again without compiled methods, including those on linked plans. Supply fresh requests and equivalent test state from the probe factory. Record construction, calls, cleanup and step ambient values in the same ordered trace. If a step suspends on a test gate, use `TaskDriver` to release it after the plan starts. Set `CompareCompletionAtReturn` only when both runs have controlled timing.

The report compares success values or declared failures, exception delivery, async task status and the supplied observations. It compares exception type, `Message` and references unless `ExceptionIdentity` gives the exact exception an identity relative to its run. It compares inner exceptions (ordered for aggregates), cleanup body exceptions and failures, and whether a cancellation token is the request token and can be canceled. Only string-valued `Exception.Data` entries at `foam.code`, `foam.docs`, `foam.step` and `foam.location` are compared. A missing or non-string value counts as absent. Other entries, stack traces and exception properties such as `HelpLink` are not compared. Use `ValueIdentity` to recognize probe-owned success values and failure payloads. Scalars and independently constructed objects use value equality by default. `ImmutableArray<T>` values of the same type are also compared by element value and order, including nested immutable arrays. A default immutable array is distinct from an empty one. Call `EnsureEquivalent()` to fail the test with all differences. `HasCompiledRoot` lets a test confirm that the original root carries a method. Neither comparison rewrites the original plan.
