---
title: "Testing"
description: "Test a single Foam step, a whole operation and a retry, and test that a missing check fails the build."
---

To test a step, you run it with an executor, as your application does, and check the value or the expected error it returns. An expected error is a failure returned as a value, such as `ProjectNotFound`, rather than an exception.

This page shows how to test a single step, a whole operation and a retry, and how to test that a missing check causes the build to fail. The examples use xUnit v3, and you only need a Foam testing package for the build test.

Most of the examples use the `RenameProject` operation from [Conditions](./conditions/index.md). It combines three steps: `GetProjectById` loads the project, `CanWrite` checks that it may be changed, and `Rename` saves the new name.

# Test a check

Test every check with a value it must allow and a value it must deny. At build time, Foam makes sure that `RenameProject` checks whether the project is writable before passing it to `Rename`. It cannot tell whether `CanWrite` decides correctly. That is what this test is for.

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

You can run `Rename` on its own in the same way, without running `CanWrite` first. Foam checks conditions only inside operations, not when you execute an individual step.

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

To change the behavior of a step within the operation, replace the service it uses. A supported way to replace an entire step in a test is [planned](./execution-plans.md).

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

# Test that a missing check fails the build

This test compiles an operation that leaves out `CanWrite` and expects the build error [FOAM401](./diagnostics/foam401.md). It also protects the `[Pre<Writable>]` attribute on the project input of `Rename`, because this attribute is what makes Foam report the error.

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
