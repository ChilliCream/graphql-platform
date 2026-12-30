---
title: "Testing"
description: "Test a single Foam step, a whole operation and a retry, replace a step in a test, and test that a missing check fails the build."
---

To test a step, you run it with an executor, as your application does, and check the value or the expected error it returns. An expected error is a failure returned as a value, such as `ProjectNotFound`, rather than an exception.

This page shows how to test a single step, a whole operation and a retry, how to replace a step in a test, and how to test that a missing check causes the build to fail. The examples use xUnit v3. You only need a Foam testing package to run a guarded step on its own, to pause a run, to record which steps ran and for the build test.

Most of the examples use the `RenameProject` operation from [Conditions](./conditions/index.md). It combines three steps: `GetProjectById` loads the project, `CanWrite` checks that it may be changed, and `Rename` saves the new name.

# Test a check

Test every check with a value it must allow and a value it must deny. Foam verifies the `Ensures` guarantee on `CanWrite`: it can succeed only if `IsWritable` answers `true`. Foam trusts that answer because of `Proves`, so the test checks whether the decision is correct.

The test file needs `using Foam;`, `using Projects;` and `using static Projects.Steps;`. Here, `Projects` is the namespace of the steps, and the static using makes the generated factory methods available by name.

```csharp
public class CanWriteTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Allows_only_writable_projects(bool writable)
    {
        var executor = new StepExecutor();
        var project = new Project(1, "Draft", writable);

        var result = await executor.ExecuteAsync(
            CanWrite(project), TestContext.Current.CancellationToken);

        Assert.Equal(writable, result.IsOk);
    }
}
```

Calling `CanWrite(project)` creates the step, and `ExecuteAsync` runs it. The step uses no services, so `new StepExecutor()` needs no service provider.

`result.IsOk` is `true` when the step succeeds and `false` when it returns an expected error.

## Test each answer of a check with When

Unlike `CanWrite`, [HasWriteAccess](./conditions/index.md#let-the-caller-decide-with-when) answers `false` for a read-only project instead of returning an error. Both answers are successes, so `result.IsOk` is always `true`.

With `When = true`, only a `true` answer proves `Writable`. Foam trusts the check, so test `result.Value` twice: expect `true` for a writable project and `false` for a read-only one.

```csharp
public class HasWriteAccessTests
{
    [Fact]
    public async Task Answers_true_for_a_writable_project()
        => Assert.True(await AskAsync(new Project(1, "Draft", Writable: true)));

    [Fact]
    public async Task Answers_false_for_a_locked_project()
        => Assert.False(await AskAsync(new Project(2, "Locked", Writable: false)));

    private static async Task<bool> AskAsync(Project project)
    {
        var result = await new StepExecutor().ExecuteAsync(
            HasWriteAccess(project), TestContext.Current.CancellationToken);

        Assert.True(result.IsOk);
        return result.Value;
    }
}
```

# Test a step that uses a service

A step gets its services from the executor's service provider, so the test registers the services that the step should use.

The test project's `TestExecutor` helper uses the `Microsoft.Extensions.DependencyInjection` package to create an executor with a single `ProjectStore` registered as a service:

```csharp
using Foam;
using Microsoft.Extensions.DependencyInjection;
using Projects;
using static Projects.Steps;

public static class TestExecutor
{
    public static IStepExecutor Create(ProjectStore store)
        => new StepExecutor(
            new ServiceCollection()
                .AddSingleton(store)
                .BuildServiceProvider());
}
```

`ProjectStore` keeps its projects in memory, so you can use the real class in the test. For a service that calls a database or an HTTP API, let the step take an interface as a parameter of `Execute` and register a fake implementation in the test.

This test creates an empty store and asks `GetProjectById` for project 99:

```csharp
public class GetProjectByIdTests
{
    [Fact]
    public async Task Reports_a_missing_project()
    {
        var executor = TestExecutor.Create(new ProjectStore());

        var result = await executor.ExecuteAsync(
            GetProjectById(99), TestContext.Current.CancellationToken);

        Assert.True(result is ProjectNotFound { Id: 99 });
    }
}
```

# Test a guarded step on its own

A test that runs a step with `Requires` on its own must name each condition it takes for granted. Reference `Foam.Testing` and call `Assume<TCondition>()` for each condition before passing the step to the executor. If the step gains a requirement, the test fails to build until it names that condition too.

This test checks that `Rename` saves the new name. The `CanWriteTests` above test the check itself.

```csharp
using Foam.Testing;

public class RenameTests
{
    [Fact]
    public async Task ExecuteAsync_Should_SaveTheName_When_TheProjectIsWritable()
    {
        var store = new ProjectStore();
        var project = new Project(1, "Draft", Writable: true);
        store.Save(project);
        var executor = TestExecutor.Create(store);

        var result = await executor.ExecuteAsync(
            Rename(project, "Launch").Assume<Writable>(), TestContext.Current.CancellationToken);

        Assert.Equal("Launch", result.Value.Name);
        Assert.Equal("Launch", store.Find(1)?.Name);
    }
}
```

One `Assume` covers the named condition on all inputs of the step. It returns the same step, so the result type stays the same and `CallLog` still records the step. The assumption is not a check. Keep it out of compositions and call it on the guarded step, not on a chain.

Call `Assume` on the step, for example `step.Assume<Writable>()` or, if the step can be null, `step?.Assume<Writable>()`. If a generic step from another project gets its type argument from a step in the test project or from a value that depends on `Assume`, write the type argument explicitly, as in `Echo<Project>(result.Value).Assume<Writable>()`. Foam cannot generate the method for a step from another project whose type argument is a private type or a type parameter of the test.

# Test a whole operation

To test a whole operation, run it with the inputs a caller would pass. Write one test for the successful case and one for each expected error.

For `RenameProject`, that means testing the renamed project, `AccessDenied` for a locked project and `ProjectNotFound` for a missing project. `TestExecutor.Create(_store)` gives the operation and the test the same store, so the test can prepare projects in it or check what the operation has saved.

```csharp
public class RenameProjectTests
{
    private readonly ProjectStore _store = new();

    [Fact]
    public async Task Saves_the_new_name()
    {
        _store.Save(new Project(1, "Draft", Writable: true));

        var result = await ExecuteAsync(RenameProject(1, "Launch"));

        Assert.Equal("Launch", result.Value.Name);
        Assert.Equal("Launch", _store.Find(1)?.Name);
    }

    [Fact]
    public async Task Denies_a_locked_project()
    {
        _store.Save(new Project(2, "Locked", Writable: false));

        var result = await ExecuteAsync(RenameProject(2, "Launch"));

        Assert.True(result is AccessDenied { Id: 2 });
    }

    [Fact]
    public async Task Reports_a_missing_project()
    {
        var result = await ExecuteAsync(RenameProject(99, "Launch"));

        Assert.True(result is ProjectNotFound { Id: 99 });
    }

    private ValueTask<RenameProject.Result> ExecuteAsync(RenameProject step)
        => TestExecutor.Create(_store)
            .ExecuteAsync(step, TestContext.Current.CancellationToken);
}
```

Checking both names matters because the operation could return the renamed project without saving it. Only read `result.Value` when you expect success, because it throws if the result contains an error.

To change the behavior of a step within the operation, replace the service it uses or [replace the step itself](#replace-a-step).

# Replace a step

Foam generates a static `Replace` method for each `[Step]` record. You pass it a function that runs instead of the step in your test. The operation itself does not change.

You can't replace a [private step](./writing-steps.md#write-a-step-as-a-private-method). Substitute its services in the test or make the step a record.

This test replaces the lookup and the permission check of `RenameProject`. It needs no store, because neither step runs:

```csharp
public class DeniedRenameTests
{
    [Fact]
    public async Task Reports_a_denied_project()
    {
        var lookup = Projects.GetProjectById.Replace(
            (step, _) => new(new Project(step.Id, "Draft", Writable: true)));
        var denied = Projects.CanWrite.Replace(
            (step, _) => new(new AccessDenied(step.Project.Id)));
        var executor = new StepExecutor(new StepRuntime(lookup, denied));

        var result = await executor.ExecuteAsync(
            RenameProject(1, "Launch"), TestContext.Current.CancellationToken);

        Assert.True(result is AccessDenied { Id: 1 });
    }
}
```

The function receives the step with the inputs of this call. Its second parameter is the `StepContext`, which holds the cancellation token and the services of the run.

`new(...)` returns the outcome, either a value or one of the errors that the step declares. An error that the step cannot return does not compile, so a test cannot simulate a failure that never happens. A [wrapper](./wrapping-steps.md) and a step whose errors Foam cannot list are the exceptions, because their functions can return any `Failure`. The function of a generic wrapper returns `Ok(value)` or `Error(error)`. Return only errors that the operation around the wrapper knows. For any other error, `ExecuteAsync` throws an `InvalidOperationException`.

`Projects.CanWrite` is the type of the step. With `using static Projects.Steps;`, the short name `CanWrite` means the generated method that creates the step, so the example writes the namespace in front. In a test class in a namespace below `Projects`, such as `Projects.Tests`, `CanWrite.Replace(...)` works too.

You can also replace a whole operation. `RenameProject.Replace(...)` stands in for it wherever another operation calls it.

## Wait inside a replacement

To wait before returning the outcome, write an `async` function. This one denies access after 30 seconds, for example to test a [timeout](./errors/timeout.md):

```csharp
var slow = Projects.CanWrite.Replace(async (step, context) =>
{
    await Task.Delay(TimeSpan.FromSeconds(30), context.CancellationToken);
    return new AccessDenied(step.Project.Id);
});
```

Pass on the token of the context, so that the test can cancel the run while the function waits.

The function can also run the step it replaces. `Pause` from the `Foam.Testing` package holds this run before the check until the test lets it continue:

```csharp
var pause = new Pause();
var held = Projects.CanWrite.Replace(async (step, context) =>
{
    await pause.WaitAsync(context.CancellationToken);
    return Projects.CanWrite.Result.From(await step.RunAsync(context));
});
```

`pause.Reached` completes when the run gets to `WaitAsync`, and `pause.Release()` lets the run continue. To hold the run after the check instead, run the step first and wait before you return its result.

This test cancels the run before the check and verifies that the project is not renamed. [`CallLog`](#check-which-steps-ran) records the steps that ran:

```csharp
using Foam.Testing;

public class CanceledRenameTests
{
    [Fact]
    public async Task Does_not_rename_after_the_caller_cancels()
    {
        var pause = new Pause();
        var lookup = Projects.GetProjectById.Replace(
            (step, _) => new(new Project(step.Id, "Draft", Writable: true)));
        var held = Projects.CanWrite.Replace(async (step, context) =>
        {
            await pause.WaitAsync(context.CancellationToken);
            return Projects.CanWrite.Result.From(await step.RunAsync(context));
        });
        var log = new CallLog();
        var executor = new StepExecutor(new StepRuntime([log], [lookup, held]));
        using var caller = new CancellationTokenSource();

        var run = executor.ExecuteAsync(
            RenameProject(1, "Launch"), caller.Token).AsTask();
        try
        {
            await pause.Reached.WaitAsync(
                TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            caller.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
            Assert.Empty(log.Calls.OfType<Rename>());
        }
        finally
        {
            pause.Release();
        }
    }
}
```

Await `Reached` with a timeout, because it never completes if nothing calls the step. Call `Release` in a `finally` block so a failed assertion does not leave the run waiting. You can call it more than once, even before the run reaches the pause.

A `Pause` works once. After `Release`, no call waits anymore. Use a new `Pause` for each place and each test.

`step.RunAsync(context)` runs the step as part of the replaced call. `context.InvokeAsync(step)` runs it as a separate call, so a [listener](./observing-steps.md#write-a-listener) sees two calls. If the function calls an operation that contains the replaced step again, the function runs for that call too. Avoid a function that does this every time, because the run would never end.

## Replace only one call

A replacement applies to every call of its step. To replace only one of them, name the operation and the number of the call with `In`.

`CompareProjects` loads two projects with the same step and compares their names:

<SyntaxTabs>
<Linq>

```csharp
[Step]
public sealed partial record CompareProjects(int First, int Second)
{
    private IStep<bool> Execute()
        => from first in GetProjectById(First)
           from second in GetProjectById(Second)
           select first.Name == second.Name;
}
```

</Linq>
<Fluent>

```csharp
[Step]
public sealed partial record CompareProjects(int First, int Second)
{
    private IStep<bool> Execute()
        => GetProjectById(First)
            .Then(first => GetProjectById(Second)
                .Map(second => first.Name == second.Name));
}
```

</Fluent>
</SyntaxTabs>

This test lets only the second lookup fail:

```csharp
public class CompareProjectsTests
{
    [Fact]
    public async Task Reports_the_second_project_as_missing()
    {
        var found = Projects.GetProjectById.Replace(
            (step, _) => new(new Project(step.Id, "Draft", Writable: true)));
        var missing = Projects.GetProjectById.Replace(
            (step, _) => new(new ProjectNotFound(step.Id)));
        var runtime = new StepRuntime(
            missing.In<CompareProjects>(call: 2), found);

        var result = await new StepExecutor(runtime).ExecuteAsync(
            CompareProjects(1, 2), TestContext.Current.CancellationToken);

        Assert.True(result is ProjectNotFound { Id: 2 });
    }
}
```

Foam counts the calls of each step from 1, in the order in which you write them in the operation. A call in a loop has one number. Without `call`, `In` covers all calls that the operation itself makes, but not those of the operations it calls.

If several replacements match a call, Foam uses the first one in the list, so put the specific one first.

## Check which steps ran

`CallLog` records every step that runs, with its inputs. It comes from the `Foam.Testing` package. Pass it to the runtime together with the replacements:

```csharp
using Foam.Testing;

public class RenameCallTests
{
    [Fact]
    public async Task Does_not_rename_a_locked_project()
    {
        var locked = new Project(1, "Draft", Writable: false);
        var lookup = Projects.GetProjectById.Replace((_, _) => new(locked));
        var log = new CallLog();
        var executor = new StepExecutor(new StepRuntime([log], [lookup]));

        await executor.ExecuteAsync(
            RenameProject(1, "Launch"), TestContext.Current.CancellationToken);

        Assert.Equal(
            [RenameProject(1, "Launch"), GetProjectById(1), CanWrite(locked)],
            log.Calls);
    }
}
```

The log starts with the step you pass to the executor. A replaced step is in it too, and a retried step appears once for every attempt. `Rename` is missing here, because the check failed.

`Retry` and `Timeout` appear in the log as steps of their own, which a test cannot write in the expected list. If the operation uses them, compare only the steps you care about, for example with `log.Calls.OfType<GetProjectById>()`.

## Test several failures with one test

If a step fails before a write, the operation must return that step's error without writing anything. An xUnit theory lets you check both outcomes for every failure you list. Each entry pairs a replacement that fails with the error you expect the operation to return:

```csharp
public class RenameFailureTests
{
    private static readonly Dictionary<string, (StepReplacement Failure, object Error)>
        s_failures = new()
        {
            ["The project is missing"] = (
                Projects.GetProjectById.Replace(
                    (step, _) => new(new ProjectNotFound(step.Id))),
                new ProjectNotFound(1)),
            ["The project is locked"] = (
                Projects.CanWrite.Replace(
                    (step, _) => new(new AccessDenied(step.Project.Id))),
                new AccessDenied(1))
        };

    public static TheoryData<string> Failures => [.. s_failures.Keys];

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task Returns_the_error_without_renaming(string failure)
    {
        var (failing, error) = s_failures[failure];
        var found = Projects.GetProjectById.Replace(
            (step, _) => new(new Project(step.Id, "Draft", Writable: true)));
        var log = new CallLog();
        var executor = new StepExecutor(new StepRuntime([log], [failing, found]));

        var result = await executor.ExecuteAsync<Project>(
            RenameProject(1, "Launch"), TestContext.Current.CancellationToken);

        Assert.Equal(error, result.Error.Value);
        Assert.Empty(log.Calls.OfType<Rename>());
    }
}
```

Put `failing` before `found` because Foam uses the first replacement that matches. If only one of several calls should fail, narrow the replacement with [`In`](#replace-only-one-call).

`ExecuteAsync<Project>` returns a `Result<Project>`. Its `Error.Value` holds any error as an `object`, so the same assertion works for every entry.

Foam doesn't tell you when an error is missing from the list. Add an entry whenever a step gets a new error. Test exceptions separately with `Assert.ThrowsAsync` because `ExecuteAsync` throws instead of returning an error.

## Rules for a replacement

- The step you pass to the executor always runs itself. Foam replaces only the steps that it calls.
- A replaced step does not start, so its services do not have to be registered.
- An exception from the function ends the operation like an exception from the step. Returning `default` throws an `InvalidOperationException`.
- The function can run more than once at the same time, for example in `ParallelForEach`.
- Foam does not tell you when nothing calls the replaced step, so check something that only the replacement can produce.

Foam does not generate `Replace` for a step that is called `Replace`, already has a member with that name, or calls another `Replace` by its short name.

# Test a retry without waiting

A test can give `Retry` and `Timeout` a clock that it moves forward itself. Both use the system clock by default, which means the test would have to wait for real time to pass between attempts.

The `Begin` step asks a store for a lease, a temporary right to use something, and returns the expected error `StoreBusy` when the store is busy. The `OpenLease` operation runs `Begin` again when it returns that error:

<SyntaxTabs>
<Linq>

```csharp
[Step]
public sealed partial record OpenLease
{
    private IStep<Lease> Execute()
        => from lease in Begin().Retry(On<StoreBusy>(
               Recurs(3) & Exponential(TimeSpan.FromMilliseconds(100))))
           select lease;
}
```

</Linq>
<Fluent>

```csharp
[Step]
public sealed partial record OpenLease
{
    private IStep<Lease> Execute()
        => Begin().Retry(On<StoreBusy>(
            Recurs(3) & Exponential(TimeSpan.FromMilliseconds(100))));
}
```

</Fluent>
</SyntaxTabs>

`Recurs(3)` allows up to three retries, and `Exponential` sets a wait before each retry, starting at 100 milliseconds and doubling each time. The `&` operator combines the two rules, as described in [Schedules](./errors/retry.md#schedules).

In the test, `Begin` uses a fake store called `LeaseStore` as its service. The store is busy for the first `BusyTries` attempts and counts every attempt in `Tries`.

## Move the clock forward in the test

The test starts `OpenLease` with a fake clock and moves the clock forward until the operation finishes.

`FakeTimeProvider` comes from the `Microsoft.Extensions.TimeProvider.Testing` package. The test file also needs two additional using directives: `using Microsoft.Extensions.Time.Testing;` for the fake clock and `using static Foam.Flow;` for `Provide`.

```csharp
[Fact]
public async Task Retries_when_the_store_is_busy()
{
    var store = new LeaseStore { BusyTries = 2 };
    var executor = new StepExecutor(
        new ServiceCollection()
            .AddSingleton(store)
            .BuildServiceProvider());
    var clock = new FakeTimeProvider();

    var run = executor.ExecuteAsync(
        Provide(OpenLease(), (TimeProvider)clock),
        TestContext.Current.CancellationToken).AsTask();

    while (!run.IsCompleted)
    {
        clock.Advance(TimeSpan.FromSeconds(1));
        await Task.Yield();
    }

    Assert.True((await run).IsOk);
    Assert.Equal(3, store.Tries);
}
```

`Provide` makes the clock available to `OpenLease` and the steps inside it. It stores the clock under the type the compiler sees, and `Retry` looks for exactly the type `TimeProvider`. Without the cast, `Retry` would not find the fake clock and would use the system clock instead.

The fake clock only moves when the test calls `Advance`. If the test awaited the operation as soon as it started, it would never reach that call, so the wait between retries could not finish.

Each new wait starts only after another failed try, so moving the clock forward by one large amount may not be enough to finish the operation. The test therefore moves the clock in a loop and uses `await Task.Yield()` to give the operation a chance to continue after each advance.

The assertions check the result and the number of tries, but do not verify how long each wait lasts.

A schedule with [`Jittered`](./errors/retry.md#stop-retrying-after-a-set-time) shortens its waits at random. To get the same waits in every run of the test, provide a random source with a fixed seed in the same way, as in `Provide(OpenLease(), new Random(42))`. Give each run its own `Random`, because it is not safe to share between runs that overlap.

# Test that a missing check fails the build

This test compiles an operation that leaves out `CanWrite` and expects the build error [FOAM401](./diagnostics/foam401.md). It also protects the `[Requires<Writable>]` attribute on the project input of `Rename`, because this attribute is what makes Foam report the error.

Every path through an operation that reaches `Rename` must first establish the `Writable` condition for that same project. In `RenameProject`, `CanWrite` establishes it after the lookup (see [Conditions](./conditions/index.md)).

Without the attribute, the code still builds and the tests that run the steps still pass. But a new operation can now rename a project without checking whether it is writable.

`FoamCompilation.Verify` compiles source text inside a test and collects the errors and warnings that Foam reports. It comes from the `Foam.Testing.Compilation` package, and the test project must reference the project that contains the steps.

<SyntaxTabs>
<Linq>

```csharp
using Foam.Testing.Compilation;

public class RenameConditionTests
{
    [Fact]
    public void Rename_needs_CanWrite()
    {
        var compilation = FoamCompilation.Verify("""
            using Foam;
            using Projects;
            using static Projects.Steps;

            [Step]
            public sealed partial record RenameUnchecked(int Id)
            {
                private IStep<Project> Execute()
                    => from project in GetProjectById(Id)
                       from renamed in Rename(project, "New")
                       select renamed;
            }
            """);

        var diagnostic = Assert.Single(compilation.Diagnostics);
        Assert.Equal("FOAM401", diagnostic.Id);
    }
}
```

</Linq>
<Fluent>

```csharp
using Foam.Testing.Compilation;

public class RenameConditionTests
{
    [Fact]
    public void Rename_needs_CanWrite()
    {
        var compilation = FoamCompilation.Verify("""
            using Foam;
            using Projects;
            using static Projects.Steps;

            [Step]
            public sealed partial record RenameUnchecked(int Id)
            {
                private IStep<Project> Execute()
                    => GetProjectById(Id)
                        .Then(project => Rename(project, "New"));
            }
            """);

        var diagnostic = Assert.Single(compilation.Diagnostics);
        Assert.Equal("FOAM401", diagnostic.Id);
    }
}
```

</Fluent>
</SyntaxTabs>

The operation `RenameUnchecked` is compiled but never run. `Verify` treats each string as a separate source file, so each string needs its own `using` directives.

If someone removes the attribute, Foam reports nothing and `Assert.Single` fails. If Foam reports a different error, the assertion on the diagnostic ID fails.

For code that should compile without any Foam errors or warnings, call `compilation.ShouldHaveNoFoamDiagnostics()`.
