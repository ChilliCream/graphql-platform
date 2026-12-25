# Foam.Testing

`Foam.Testing` records which steps a test ran, prints plans and compares a generated method with its plan.

To run a function instead of a step, you do not need this package. Every generated step has a `Replace` method, see [Replace a step](https://chillicream.com/docs/foam/testing#replace-a-step) (`docs/testing.md` in the `Foam` package).

## Record the steps that ran

`CallLog` is a listener. Pass it to the runtime of the test, with replacements if the test needs them. If your steps live in `YourNamespace` and `Load` declares the error `Missing`:

```csharp
using Foam;
using Foam.Testing;
using YourNamespace;
using static YourNamespace.Steps;

var missing = YourNamespace.Load.Replace((step, _) => new(new Missing(step.Id)));
var log = new CallLog();
var executor = new StepExecutor(new StepRuntime([log], [missing]));

var result = await executor.ExecuteAsync(Lookup(42));
```

`log.Calls` then holds `Lookup(42)` and `Load(42)`. The steps are in the order in which they started, each with its inputs:

- The step given to the executor comes first. If a test runs a plan itself, the step of that plan is not in the log.
- A replaced step is in the log. A retried step is there once for each attempt.
- An operator step such as `Retry` or `Timeout` is in the log too. A test cannot write it in an expected list, because it holds steps that Foam generates. Compare only the steps you care about, such as `log.Calls.OfType<Load>()`.
- Steps that Foam builds for itself, such as those of `Then` and `WhenAll`, are not in the log. The steps they call are.
- Reference inputs are not copied, so a later change to such an object shows in the log.
- A log records every run of its runtime. Use a new log and a new runtime for each test.

## Print a plan

`plan.ToText()` prints the tree for snapshots, with the static step type of each call. It expands linked plans and marks recursive links instead of following them. The plan model is [experimental](../../../../docs/foam/runtime-plans.md) (`docs/runtime-plans.md` in the `Foam` package).

## Test diagnostics

To assert on Foam compiler diagnostics, install the separate `Foam.Testing.Compilation` package. `Foam.Testing` does not depend on Roslyn.

## Compare compiled methods and nodes

`PlanParity.CompareAsync(plan, createProbe)` runs the original plan and then runs it again without compiled methods, including those on linked plans. Supply fresh requests and equivalent test state from the probe factory. Record construction, calls, cleanup and step ambient values in the same ordered trace. If a step suspends on a test gate, use `TaskDriver` to release it after the plan starts. Set `CompareCompletionAtReturn` only when both runs have controlled timing.

The report compares success values or declared failures, exception delivery, async task status and the supplied observations. It compares exception type, `Message` and references unless `ExceptionIdentity` gives the exact exception an identity relative to its run. It compares inner exceptions (ordered for aggregates), cleanup body exceptions and failures, and whether a cancellation token is the request token and can be canceled. Only string-valued `Exception.Data` entries at `foam.code`, `foam.docs`, `foam.step` and `foam.location` are compared. A missing or non-string value counts as absent. Other entries, stack traces and exception properties such as `HelpLink` are not compared. Use `ValueIdentity` to recognize probe-owned success values and failure payloads. Scalars and independently constructed objects use value equality by default. `ImmutableArray<T>` values of the same type are also compared by element value and order, including nested immutable arrays. A default immutable array is distinct from an empty one. Call `EnsureEquivalent()` to fail the test with all differences. `HasCompiledRoot` lets a test confirm that the original root carries a method. Neither comparison rewrites the original plan.
