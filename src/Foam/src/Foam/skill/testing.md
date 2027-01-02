# Test steps

Read [SKILL.md](SKILL.md) first. This page adds files to its `ProjectTracker` project. The tests use xUnit, and nothing in Foam depends on the test framework. For depth, see the guide on [replacing a step in a test](../testing.md#replace-a-step).

**In a separate test project**, reference the application and add `global using Foam;` and `global using ProjectTracker;`. Use `Projects.GetById.Replace(...)` for the grouped step and `RenameProject.Replace(...)` for the operation.

**Pass `TestContext.Current.CancellationToken` to `ExecuteAsync` in a test.** xunit.v3 reports the warning xUnit1051 at a call without a token, and a test project that treats warnings as errors then does not build.

| To test                                    | Do                                                                                                                                                                                                                                                                                                                                                                          |
| ------------------------------------------ | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| A leaf                                     | Run it alone with `new StepExecutor(services)` and give it real or fake services. For a private condition, test through the operation. For a guarded step with a visible condition, reference `Foam.Testing` and call `Assume<TCondition>()` on the step once per required condition. With `When`, check `result.Value` for both answers. `result.IsOk` is `true` for both. |
| A check                                    | Test `Projects.CanWrite` with a writable project and a read-only one. Foam verifies its `Ensures` guarantee but trusts the answer from `IsWritable` because of `Proves`.                                                                                                                                                                                                    |
| A use case                                 | Run the composition and **replace** the steps that touch the outside world, or the one step whose outcome the test is about. The composition under test does not change: its generated code runs, as in production.                                                                                                                                                         |
| That a use case handles an error           | Replace the step that can return it with a function that returns it                                                                                                                                                                                                                                                                                                         |
| That code builds without a FOAM diagnostic | The build of the project. The package `Foam.Testing.Compilation` is for tests that compile source text, see the end of this page.                                                                                                                                                                                                                                           |

For a lookup with `[return: Requires<Authorized>]`, use `lookup.Assume<Authorized>()` only in an [isolated test](../testing.md#test-a-lookup-that-asks-for-a-check). This tests the lookup, not permission. Test the operation with access granted and denied. To protect the attribute itself, compile a caller without the check and expect [FOAM411](../diagnostics/foam411.md).

## Replace a step

Every step has a generated static `Replace` method. It takes a function that runs instead of the step, and returns a `StepReplacement`. Pass the replacements to a `StepRuntime`, the runtime to a `StepExecutor`, and run the use case as the application does.

```csharp
// CopyName.cs
namespace ProjectTracker;
[Step]
public sealed partial record CopyName(int From, int To)
{
    private IStep<Project> Execute()
        => from source in Projects.GetById(From)
           from target in Projects.GetById(To)
           where Projects.CanWrite(target)
           from renamed in Projects.Write.Rename(target, source.Name)
           select renamed;
}
```

```csharp
// RenameProjectTests.cs
using Microsoft.Extensions.DependencyInjection;
using Xunit;
namespace ProjectTracker.Tests;
public sealed class RenameProjectTests
{
    // The lookup returns a read-only project, the check passes and the write saves nothing, so these tests need no store.
    private static readonly StepReplacement s_found =
        Projects.GetById.Replace((step, context) => new(new Project(step.Id, $"Project {step.Id}", IsWritable: false)));
    private static readonly StepReplacement s_allowed = Projects.CanWrite.Replace((step, context) => new(default(Unit)));
    private static readonly StepReplacement s_saved =
        Projects.Write.Rename.Replace((step, context) => new(step.Project with { Name = step.Name }));

    [Fact]
    public async Task RenameProject_Should_ReturnTheRenamedProject_When_EveryStepSucceeds()
    {
        // arrange
        var executor = new StepExecutor(new StepRuntime(s_found, s_allowed, s_saved));
        // act
        var result = await executor.ExecuteAsync(new RenameProject(1, "Launch"), TestContext.Current.CancellationToken);
        // assert
        Assert.Equal(new Project(1, "Launch", false), result.Value);
    }

    [Fact]
    public async Task RenameProject_Should_FailWithAccessDenied_When_TheCheckFails()
    {
        // arrange
        var denied = Projects.CanWrite.Replace((step, context) => new(new AccessDenied(step.Project.Id)));
        var executor = new StepExecutor(new StepRuntime(denied, s_found, s_allowed, s_saved));
        // act
        var result = await executor.ExecuteAsync(new RenameProject(1, "Launch"), TestContext.Current.CancellationToken);
        // assert
        Assert.True(result is AccessDenied { Id: 1 });
    }

    [Fact]
    public async Task CopyName_Should_FailWithProjectNotFound_When_TheTargetIsMissing()
    {
        // arrange
        var missing = Projects.GetById.Replace((step, context) => new(new ProjectNotFound(step.Id))).In<CopyName>(call: 2);
        var executor = new StepExecutor(new StepRuntime(missing, s_found, s_saved));
        // act
        var result = await executor.ExecuteAsync(new CopyName(1, 2), TestContext.Current.CancellationToken);
        // assert
        Assert.True(result is ProjectNotFound { Id: 2 });
    }

    [Fact]
    public async Task RenameProject_Should_Stop_When_TheCallerCancelsDuringTheCheck()
    {
        // arrange
        using var caller = new CancellationTokenSource();
        var waiting = Projects.CanWrite.Replace(async (step, context) =>
        {
            caller.Cancel();
            await Task.Delay(Timeout.Infinite, context.CancellationToken);
            return new AccessDenied(step.Project.Id);
        });
        var executor = new StepExecutor(new StepRuntime(s_found, s_saved, waiting));
        // act
        Task RunAsync() => executor.ExecuteAsync(new RenameProject(1, "Launch"), caller.Token).AsTask();
        // assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(RunAsync);
    }

    [Fact]
    public async Task Replacement_Should_NotApply_When_TheStepIsPassedToTheExecutor()
    {
        // arrange
        var denied = Projects.CanWrite.Replace((step, context) => new(new AccessDenied(step.Project.Id)));
        var executor = new StepExecutor(new StepRuntime(denied));
        // act
        var result = await executor.ExecuteAsync(
            Projects.CanWrite(new Project(1, "Draft", IsWritable: true)), TestContext.Current.CancellationToken);
        // assert
        Assert.True(result.IsOk);
    }

    [Fact]
    public async Task Replacement_Should_Throw_When_ItReturnsNoOutcome()
    {
        // arrange
        var executor = new StepExecutor(new StepRuntime(Projects.GetById.Replace((step, context) => default)));
        // act
        Task RunAsync() => executor.ExecuteAsync(new RenameProject(1, "Launch"), TestContext.Current.CancellationToken).AsTask();
        // assert
        await Assert.ThrowsAsync<InvalidOperationException>(RunAsync);
    }

    [Fact]
    public async Task RenameProject_Should_UseTheReplacements_When_TheContainerHoldsTheRuntime()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddSingleton(new StepRuntime(s_found, s_allowed, s_saved)).AddFoam();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        var executor = scope.ServiceProvider.GetRequiredService<IStepExecutor>();
        // act
        var result = await executor.ExecuteAsync(new RenameProject(7, "Launch"), TestContext.Current.CancellationToken);
        // assert
        Assert.Equal("Launch", result.Value.Name);
    }

    [Fact]
    public async Task GetById_Should_FailWithProjectNotFound_When_TheStoreHasNoSuchProject()
    {
        // arrange
        await using var services = new ServiceCollection().AddSingleton<ProjectStore>().BuildServiceProvider();
        // act
        var result = await new StepExecutor(services).ExecuteAsync(Projects.GetById(3), TestContext.Current.CancellationToken);
        // assert
        Assert.True(result is ProjectNotFound { Id: 3 });
    }
}
```

**The function** receives the step with the inputs of this call, and the `StepContext`. It returns a `ValueTask` of the step's own result type. A value and each error that the step declares convert to that type, so `new(value)` and `new(error)` are complete outcomes, and an `async` function returns the value or the error itself. An error that the step does not declare does not compile, so a test cannot simulate a failure that the step never returns. The function of a [wrapper](wrappers.md), or of a step whose errors Foam cannot list, can return any `Failure`, such as `Error(new X(...))`. The function of a generic wrapper returns the plain `Result<T>`, so write `Ok(value)` for a value too. Return only errors that the composition around the wrapper knows: for any other one, `ExecuteAsync` throws an `InvalidOperationException`. `Unit` is `default(Unit)`.

**Use the step type for `Replace`.** In another namespace, import `ProjectTracker` and name the group. The replacement must return a declared outcome:

```csharp
// Wrong.cs
using ProjectTracker;
namespace Billing.Tests;

public static class Replacements
{
    public static StepReplacement Denied { get; } = Projects.CanWrite.Replace((step, context) => new(new AccessDenied(step.Project.Id)));
    // Wrong: CS1503. Projects.GetById cannot fail with AccessDenied.
    public static StepReplacement Undeclared { get; } = Projects.GetById.Replace((step, context) => new(new AccessDenied(step.Id)));
}
```

## Limit a replacement

- **A replacement applies to every call of its step**, in every composition that the run reaches.
- **`.In<TComposition>()`** limits it to the calls that this composition makes itself, not the calls of the compositions that it calls.
- **`.In<TComposition>(call: n)`** selects one of those calls. The calls of one step are counted from 1 in the order in which the composition is written. A call in a loop has one number for all items, and calls in different branches have different numbers.
- **The first match wins.** List the limited replacement before the general one, as `CopyName_Should_FailWithProjectNotFound_When_TheTargetIsMissing` does.

## Know the rules

- **The step that you pass to the executor runs itself.** Only the steps that it calls are replaced. To run a function instead of the whole use case, call the use case from the composition under test and replace it there: `RenameProject.Replace(...)` works like any other.
- **A replaced step does not start.** Its services are not resolved, so a test needs only the services of the steps that still run. The arguments of the call are still computed.
- **The type of the step decides.** A replacement also applies to a step that a wrapper such as `Retry` receives.
- **An exception from the function** ends the run like an exception from the step. Returning `default` throws an `InvalidOperationException`.
- **To wait in the function, make it `async`**, and pass `context.CancellationToken` to what it awaits. The composition waits for it even when every step is synchronous.
- **The function can run concurrently**, in `ParallelForEach` or when tests share a runtime. A `StepRuntime` holds no state of a run, so tests can share one.
- **A replacement that nothing calls reports nothing.** Assert something that only the replacement can produce.
- **A runtime takes [listeners](observing.md) and replacements together**: `new StepRuntime(listeners, replacements)`. The listener of a replaced call gets the step that the composition calls and the outcome of the function.
- **A step has no `Replace`** when it is named `Replace` or declares a member with that name.

## Use the other tools when you need them

- **A retry or a deadline without real waiting.** `Retry` and `Timeout` read the clock from the scope, and jitter reads a `Random`. Provide your own around the step: `Provide(step, (TimeProvider)clock)` and `Provide(step, new Random(42))`. Foam ships no fake clock.
- **The package `Foam.Testing`** has `CallLog`, a listener that records each called step with its inputs. Pass it with the replacements, `new StepRuntime([log], [denied])`, and compare `log.Calls` with the steps you expect. The log starts with the step that you pass to the executor. A replaced step is in it, a retried step once for each attempt, and `Retry` and `Timeout` themselves too. `PlanParity.CompareAsync` compares a plan with and without its generated code. The plan model is experimental. `Pause` holds a run inside a `Replace` function: await `pause.WaitAsync(context.CancellationToken)` there, and in the test await `pause.Reached` with a timeout and call `pause.Release()` in a `finally` block.
- **The package `Foam.Testing.Compilation`** compiles source text with the Foam compiler in a test: `FoamCompilation.Verify(source).ShouldHaveNoFoamDiagnostics()`, with the diagnostics in `result.Diagnostics`. Use it to test a code generator or a template that writes steps. For the steps of the project itself, the build already is that test.
