# Wrappers, generic steps and shared projects

Read [SKILL.md](SKILL.md) first. This page adds files to its `ProjectTracker` project. For depth, see the guide on [wrapping steps](../wrapping-steps.md).

Reuse in Foam comes from small steps. A leaf is reused by calling it from many compositions. A **wrapper** reuses what happens around a step: it is a composition that receives the work as an input of type `IStep<T>` and decides what runs before it, after it, or while it runs.

| To                                                                                                                                                | Use                                                |
| ------------------------------------------------------------------------------------------------------------------------------------------------- | -------------------------------------------------- |
| Add behaviour that is part of the program and that a reader should see at the call, such as a transaction, an audit entry, a lock or a call limit | A wrapper                                          |
| Time, log or trace steps without a change to any call                                                                                             | A listener, see [observing](observing.md)          |
| Run two or three steps in a fixed order for one use case                                                                                          | A plain composition. It needs no `IStep<T>` input. |

## Write a wrapper

`Audited<T>` writes an audit entry when the work has succeeded. `RetryWhenBusy<T>` is a wrapper around a step from the `Foam.Resilience` package.

```csharp
// Audited.cs
global using static ProjectTracker.OperatorsExtensions;
using Foam.Resilience;
using static Foam.Resilience.Schedule;
namespace ProjectTracker;
public sealed record StoreBusy;
public sealed class AuditLog
{
    public List<string> Entries { get; } = [];
}
public static partial class Audits
{
    public static partial class Write
    {
        [Step]
        public readonly partial record struct Record(string Action)
        {
            private void Execute(AuditLog log) => log.Entries.Add(Action);
        }
    }
}
public static partial class Operators
{
    [Step]
    public sealed partial record Audited<T>(IStep<T> Next, string Action)
    {
        private IStep<T> Execute() => Next.Do(Audits.Write.Record(Action));
    }
    [Step]
    public sealed partial record RetryWhenBusy<T>(IStep<T> Next)
    {
        private IStep<T> Execute() => Next.Retry(On<StoreBusy>(Recurs(2) & Spaced(TimeSpan.FromMilliseconds(10))));
    }
    [Step]
    public sealed partial record OrNull<T>(IStep<T> Next) where T : class
    {
        private IStep<T?> Execute() => Next.Map(value => (T?)value).OrElse(_ => Ok<T?>(null));
    }
    [Step]
    public sealed partial record NameOf(IStep<Project> Next)
    {
        private IStep<string> Execute() => Next.Map(project => project.Name);
    }
}
[Step]
public sealed partial record RenameAudited(int Id, string Name)
{
    private IStep<string> Execute() => new RenameProject(Id, Name).RetryWhenBusy().Audited($"rename {Id}").NameOf();
}
```

Foam generates two ways to call a wrapper whose first input is the `IStep<T>`: the factory `Audited(work, "rename 1")`, and a method on the step, `work.Audited("rename 1")`. Both build the same plan. The method form is an extension method in the namespace of the wrapper, so a file outside of that namespace needs `using ProjectTracker;` for it.

| The wrapper adds                                          | Body of `Execute`                                                                                                             |
| --------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------- |
| Work before the child                                     | `Audits.Write.Record("start").Then(Next)`                                                                                     |
| Work after the child succeeded                            | `Next.Do(Audits.Write.Record("done"))`                                                                                        |
| Cleanup after every outcome                               | `Next.Finally(Audits.Write.Record("end"))`. The cleanup step returns no value and cannot fail.                                |
| A resource for the steps inside                           | `Provide(Next, resource)`, or `Using(Connections.Open(), resource => Provide(Next, resource))`, see [resources](resources.md) |
| A retry or a deadline                                     | `Next.Retry(...)`, `Next.Timeout(...)`, see [recovery](recovery.md)                                                           |
| A changed value or type, in a wrapper that is not generic | `Next.Map(project => project.Name)`, as `NameOf` does                                                                         |

Follow these rules. The build checks them:

- **One child.** A wrapper has exactly one positional input of type `IStep<T>`, and a parameterless `Execute`. Put the child first and call it `Next`. A generic wrapper returns the `IStep<T>` of its child: it has at most two type parameters without constraints, and the first is the type of the child and of the result ([FOAM505](../diagnostics/foam505.md)). The first can have `where T : class`, and then the result can be `IStep<T?>`, as in `OrNull`. Only a wrapper that is not generic can return another type, as `NameOf` does.
- **Run `Next` exactly once on each path that succeeds.** A path that returns a value without it, or runs it twice, is [FOAM506](../diagnostics/foam506.md). `Retry` may run it again, because it does so only after a failure.
- **Let the errors of `Next` pass**, so that the composition that calls the wrapper sees and handles them. A wrapper does not know them. It can handle all of them, or name types without a condition and end with `_ => error`. Any other handler is [FOAM507](../diagnostics/foam507.md).
- **`OrNull` hides every error on purpose**, also one added later. Use it when a reason, such as "access denied", would tell the caller that something exists. Exceptions pass through.
- **A check inside a wrapper that recovers does not count outside it.** After `OrNull(...)`, a step that needs the check is [FOAM401](../diagnostics/foam401.md). Put that step inside the wrapper too. Foam trusts the contract of a handwritten wrapper from another assembly: if it hides errors of its child without declaring that, a check inside it still counts.
- **The order of wrappers is the order of the work.** `work.RetryWhenBusy().Audited(...)` writes one entry after all attempts. `work.Audited(...).RetryWhenBusy()` puts the audit inside each attempt.

**You can pass a wrapper straight to `ExecuteAsync`.** A generic wrapper then returns the plain `Result<T>`, with the error of the child as an untyped `Failure`. A wrapper that is not generic, such as `NameOf`, has a result type of its own, with `Failure` as the case for the errors of the child, unless it handles all of them. When the caller needs one case per error, call the wrapper inside a composition, such as `RenameAudited`, and run that. The program below shows all three.

```csharp
// Wrong.cs
namespace ProjectTracker;
public static partial class Operators
{
    // Wrong: FOAM506. The path through Ok never runs Next. Return Next, or compose it.
    [Step]
    public sealed partial record Cached(IStep<int> Next, int? Known)
    {
        private IStep<int> Execute() => Known is { } value ? Ok(value) : Next;
    }
    // Wrong: FOAM505. Two children. Keep one IStep<T> input and pass other work as a second wrapper.
    [Step]
    public sealed partial record Both<T>(IStep<T> Next, IStep<T> Other)
    {
        private IStep<T> Execute() => Next.Then(Other);
    }
}
```

## Write a generic step

A step can have type parameters in two forms, and every other form is [FOAM505](../diagnostics/foam505.md):

- **A generic wrapper**, as above: the first type parameter is the type of the child and of the result.
- **A generic leaf.** It has at most two type parameters, and both can have constraints. It cannot be a Mocha message. A leaf that cannot fail returns nothing or any value: a generic lookup returns `T?` and reports "nothing found" as `null`, and the composition decides what that means. A leaf that can fail returns `Result<X>`, where neither `X` nor any of its error types depends on a type parameter: `Result<Unit>` with `Error(new AccessDenied(...))` builds, `Result<T>` and `Error(new DeniedFor<T>(...))` do not. So one check can prove many conditions, see [conditions](conditions.md):

```csharp
// RequirePermission.cs
namespace ProjectTracker;
public interface IPermission { static abstract bool Allows(Project project); }
public sealed class Printable : IPermission { public static bool Allows(Project project) => project.IsWritable; }
public static partial class Projects
{
    [Step]
    public readonly partial record struct RequirePermission<TProof>([Proves(nameof(TProof))] Project Project)
        where TProof : IPermission
    {
        private Result<Unit> Execute() => TProof.Allows(Project) ? Ok() : Error(new AccessDenied(Project.Id));
    }
    [Step]
    public readonly partial record struct Print([Requires<Printable>] Project Project)
    {
        private string Execute() => $"Printed {Project.Name}";
    }
}
[Step]
public sealed partial record PrintProject(int Id)
{
    private IStep<string> Execute()
        => Projects.GetById(Id).Do(project => Projects.RequirePermission<Printable>(project)).Then(project => Projects.Print(project));
}
```

- **Write the type arguments when C# cannot infer them**, as in `Projects.RequirePermission<Printable>(...)`. `Audited(work, ...)` infers `T` from the work, also when the wrapper is in a referenced project. A few forms of a referenced wrapper still need the type argument, for example the method form after a `ForEach` whose body is `Ok(...)` of values of earlier steps. The build then reports [FOAM206](../diagnostics/foam206.md), which asks for it.
- **Map a value that names a generated type inside the work**, as in `Transaction(Projects.GetErrors().Map(errors => errors.Count))`. A wrapper from a referenced project cannot take `List<Projects.GetById.Error>` as `T`, not even as a written type argument, because the type exists only after generation.
- **To require a generic wrapper such as `Transaction<T>`, name the type that it provides:** `[Requires<TransactionScope>]` on the record, see [resources](resources.md). `[Requires<Wrapper>]` itself works only for a wrapper that is not generic.

## Share steps between projects

Steps in a class library work like steps in the same project. Foam stores the contract of each step in the compiled assembly: its errors, its `[Requires]`, `[Ensures]` and `[Proves]` conditions and its `[Scoped]` resources. The build of the project that calls a step checks against that contract.

- **Expose the group, step, inputs, values and errors.** A less visible error is [FOAM222](../diagnostics/foam222.md). A condition may stay private: use the library's check step.
- **Import the namespace**, for example `using Billing;` for `Invoices.GetById(id)` and chained wrappers. Import `Billing.OperatorsExtensions` statically only for shared operators. Avoid a group name that hides an imported group. A second project cannot extend a group.
- **Register the services that the library's leaves need** in the host. `ValidateOnStart()` in the host also covers referenced projects, see [running](running.md).
- **Put shared wrappers, such as `Transaction<T>`, in the project that owns the resource.** Every use case then opens it the same way.

## Run it

```csharp
// Program.cs
using Microsoft.Extensions.DependencyInjection;
using ProjectTracker;

var log = new AuditLog();
await using var services = new ServiceCollection().AddSingleton<ProjectStore>().AddSingleton(log).BuildServiceProvider();
var executor = new StepExecutor(services);

foreach (var id in new[] { 1, 2 })
{
    Console.WriteLine(await executor.ExecuteAsync(new RenameAudited(id, "Launch")) switch
    {
        string name => $"Renamed to {name}",
        ProjectNotFound missing => $"Project {missing.Id} is missing",
        AccessDenied denied => $"Project {denied.Id} is read-only"
    });
}

Console.WriteLine($"Audit: {string.Join(", ", log.Entries)}");
Console.WriteLine((await executor.ExecuteAsync(new PrintProject(1))).Value);
Console.WriteLine($"Project 2 printed: {(await executor.ExecuteAsync(new PrintProject(2))).IsOk}");

var direct = await executor.ExecuteAsync(Audited(new RenameProject(2, "Launch"), "direct"));
Console.WriteLine(direct.IsOk ? direct.Value.Name : $"Failed: {direct.Error.Value}");
Console.WriteLine(await executor.ExecuteAsync(NameOf(Projects.GetById(3))) switch
{
    string name => name,
    Failure failure => $"Failed: {failure.Value}"
});
```

```text
Renamed to Launch
Project 2 is read-only
Audit: rename 1
Printed Launch
Project 2 printed: False
Failed: AccessDenied { Id = 2 }
Failed: ProjectNotFound { Id = 3 }
```
