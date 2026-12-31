# Foam.Testing

`Foam.Testing` pauses a run, records which steps a test ran, runs a step without its checks, prints plans and compares a generated method with its plan.

To run a function instead of a step, you do not need this package. Every generated step has a `Replace` method, see [Replace a step](https://chillicream.com/docs/foam/testing#replace-a-step) (`docs/testing.md` in the `Foam` package).

## Record the steps that ran

`CallLog` is a listener. Pass it to the runtime of the test, with replacements if the test needs them. Here the query `GetProject` calls `Projects.GetById`, which can return `ProjectNotFound`:

```csharp
using Foam;
using Foam.Testing;
using ProjectTracker;

var missing = Projects.GetById.Replace((step, _) => new(new ProjectNotFound(step.Id)));
var log = new CallLog();
var executor = new StepExecutor(new StepRuntime([log], [missing]));

var result = await executor.ExecuteAsync(new GetProject(42));
```

`log.Calls` then holds `new GetProject(42)` and `Projects.GetById(42)`. The steps are in the order in which they started, each with its inputs:

- The step given to the executor comes first. If a test runs a plan itself, the step of that plan is not in the log.
- A replaced step is in the log. A retried step is there once for each attempt.
- An operator step such as `Retry` or `Timeout` is in the log too. A test cannot write it in an expected list, because it holds steps that Foam generates. Compare only the steps you care about, such as `log.Calls.OfType<Projects.GetById>()`.
- Steps that Foam builds for itself, such as those of `Then` and `WhenAll`, are not in the log. The steps they call are.
- Reference inputs are not copied, so a later change to such an object shows in the log.
- A log records every run of its runtime. Use a new log and a new runtime for each test.

## Pause a run

`Pause` holds a run inside a replacement until the test releases it. With the same imports as above, an xUnit test can hold the run before `Projects.GetById` executes:

```csharp
var pause = new Pause();
var held = Projects.GetById.Replace(async (step, context) =>
{
    await pause.WaitAsync(context.CancellationToken);
    return Projects.GetById.Result.From(await step.RunAsync(context));
});
var executor = new StepExecutor(new StepRuntime(held));
var run = executor.ExecuteAsync(new GetProject(42), TestContext.Current.CancellationToken).AsTask();
try
{
    await pause.Reached.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    Assert.False(run.IsCompleted);
}
finally
{
    pause.Release();
}
var result = await run;
```

Await `Reached` with a timeout in case the run never calls the replacement. Pass the context's cancellation token to `WaitAsync` so canceling the run stops the wait without releasing other calls. Call `Release` in `finally` so the run can continue even if the assertion fails.

`Release` frees current and future waits. You can call it early or more than once. Use a new `Pause` for each place and each test.

## Run a step without its checks

A step with `[Requires<Writable>]` relies on a check that runs before it. If the condition is private to the group, test through the operation instead. In a test that runs the step on its own, name each condition that the test takes for granted:

```csharp
// Projects.Write.Rename has [Requires<Writable>, Requires<Active>] Project
var result = await executor.ExecuteAsync(
    Projects.Write.Rename(project, "Launch").Assume<Writable>().Assume<Active>());
```

`Assume` returns the step itself, so the result keeps its type and `log.Calls` holds `Projects.Write.Rename(project, "Launch")`. One call covers the condition on all inputs of the step, or on its record.

- Foam generates `Assume` only in projects that reference `Foam.Testing` and only for steps that require a condition. Without that reference, your project can still see `Assume` if a project that uses the package shares its internals with yours.
- `Assume` does not build in a composition. Run the check there.
- Write `Assume` on the step, not on a chain: `Projects.Write.Rename(project, "Launch").Assume<Writable>().Map(...)`.
- Call `Assume` on the step: `step.Assume<Writable>()`, or `step?.Assume<Writable>()` if the step can be null. Foam does not follow assumptions through delegates.
- For a generic step or wrapper from another project, write the type argument if C# infers it from something Foam cannot see yet. This includes a step from the test project, a variable that holds the result of `Assume`, or a value from running such a step: `Projects.Echo<Project>(a.Value).Assume<Writable>()`.
- A generic step from another project has no `Assume` if its type argument is a type parameter or a private type of the test.

## Print a plan

`plan.ToText()` prints the tree for snapshots, with the static step type of each call. It expands linked plans and marks recursive links instead of following them. The plan model is [experimental](../../../../docs/foam/runtime-plans.md) (`docs/runtime-plans.md` in the `Foam` package).

## Test diagnostics

To assert on Foam compiler diagnostics, install the separate `Foam.Testing.Compilation` package. `Foam.Testing` does not depend on Roslyn.

## Compare compiled methods and nodes

`PlanParity.CompareAsync(plan, createProbe)` runs the original plan and then runs it again without compiled methods, including those on linked plans. Supply fresh requests and equivalent test state from the probe factory. Record construction, calls, cleanup and step ambient values in the same ordered trace. If a step suspends on a test gate, use `TaskDriver` to release it after the plan starts. Set `CompareCompletionAtReturn` only when both runs have controlled timing.

The report compares success values or declared failures, exception delivery, async task status and the supplied observations. It compares exception type, `Message` and references unless `ExceptionIdentity` gives the exact exception an identity relative to its run. It compares inner exceptions (ordered for aggregates), cleanup body exceptions and failures, and whether a cancellation token is the request token and can be canceled. Only string-valued `Exception.Data` entries at `foam.code`, `foam.docs`, `foam.step` and `foam.location` are compared. A missing or non-string value counts as absent. Other entries, stack traces and exception properties such as `HelpLink` are not compared. Use `ValueIdentity` to recognize probe-owned success values and failure payloads. Scalars and independently constructed objects use value equality by default. `ImmutableArray<T>` values of the same type are also compared by element value and order, including nested immutable arrays. A default immutable array is distinct from an empty one. Call `EnsureEquivalent()` to fail the test with all differences. `HasCompiledRoot` lets a test confirm that the original root carries a method. Neither comparison rewrites the original plan.
