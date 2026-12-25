# Wrappers, generic steps and shared projects

Read [SKILL.md](SKILL.md) first. This page adds files to its `Projects` project. For depth, see the guide on [wrapping steps](../wrapping-steps.md).

Reuse in Foam comes from small steps. A leaf is reused by calling it from many compositions. A **wrapper** reuses what happens around a step: it is a composition that receives the work as an input of type `IStep<T>` and decides what runs before it, after it, or while it runs.

| To | Use |
|---|---|
| Add behaviour that is part of the program and that a reader should see at the call, such as a transaction, an audit entry or a lock | A wrapper |
| Time, log or trace steps without a change to any call | A listener, see [observing](observing.md) |
| Run two or three steps in a fixed order for one use case | A plain composition. It needs no `IStep<T>` input. |

## Write a wrapper

`Audited<T>` writes an audit entry when the work has succeeded. `RetryWhenBusy<T>` is a wrapper around a step from the `Foam.Resilience` package.

```csharp
// Audited.cs
using Foam.Resilience;
using static Foam.Resilience.Schedule;

namespace Projects;

public sealed record StoreBusy;

public sealed class AuditLog
{
    public List<string> Entries { get; } = [];
}

[Step]
public readonly partial record struct RecordAudit(string Action)
{
    private void Execute(AuditLog log) => log.Entries.Add(Action);
}

[Step]
public sealed partial record Audited<T>(IStep<T> Next, string Action)
{
    private IStep<T> Execute() => Next.Do(RecordAudit(Action));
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

[Step]
public sealed partial record RenameAudited(int Id, string Name)
{
    private IStep<string> Execute() => RenameProject(Id, Name).RetryWhenBusy().Audited($"rename {Id}").NameOf();
}
```

Foam generates two ways to call a wrapper whose first input is the `IStep<T>`: the factory `Audited(work, "rename 1")`, and a method on the step, `work.Audited("rename 1")`. Both build the same plan. The method form is an extension method in the namespace of the wrapper, so a file outside of that namespace needs `using Projects;` for it.

| The wrapper adds | Body of `Execute` |
|---|---|
| Work before the child | `Before().Then(Next)` |
| Work after the child succeeded | `Next.Do(After())` |
| Cleanup after every outcome | `Next.Finally(Cleanup())`. The cleanup step returns no value and cannot fail. |
| A resource for the steps inside | `Provide(Next, resource)`, or `Using(Open(), resource => Provide(Next, resource))`, see [resources](resources.md) |
| A retry or a deadline | `Next.Retry(...)`, `Next.Timeout(...)`, see [recovery](recovery.md) |
| A changed value or type, in a wrapper that is not generic | `Next.Map(project => project.Name)`, as `NameOf` does |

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
namespace Projects;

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
```

## Write a generic step

A step can have type parameters in two forms, and every other form is [FOAM505](../diagnostics/foam505.md):

- **A generic wrapper**, as above: the first type parameter is the type of the child and of the result.
- **A generic leaf that cannot fail.** It returns a plain value or nothing, and its type parameters can have constraints. A generic leaf cannot return a `Result`, so it has no errors. Report "nothing found" as a value, such as `null`, and let the composition decide what that means:

```csharp
// Cache.cs
namespace Projects;

public sealed class Cache
{
    public Dictionary<string, object> Entries { get; } = [];
}

[Step]
public readonly partial record struct FindCached<T>(string Key) where T : class
{
    private T? Execute(Cache cache) => cache.Entries.GetValueOrDefault(Key) as T;
}

[Step]
public sealed partial record GetProjectCached(int Id)
{
    private IStep<Project> Execute()
        => FindCached<Project>($"project {Id}")
            .Then(IStep<Project> (cached) => cached is null ? GetProjectById(Id) : Ok(cached));
}
```

- **Write the type arguments when C# cannot infer them**, as in `FindCached<Project>(...)`. `Audited(work, ...)` infers `T` from the work, also when the wrapper is in a referenced project. Such a wrapper still needs the type argument when the work itself computes its result from the value of an earlier step, as `b` in `Audited<int>(Load(id).Finally(Save()).Map(c => c + b), "sum")`, or when it is a `ForEach` whose body is `Ok(...)` of such values. Without it, the build reports [FOAM206](../diagnostics/foam206.md), or [FOAM201](../diagnostics/foam201.md) for a `Map` after `Finally` as above. The message of FOAM201 does not name the type argument.
- **Map a value that names a generated type inside the work**, as in `Transaction(GetErrors().Map(errors => errors.Count))`. A wrapper from a referenced project cannot take `List<GetProjectById.Error>` as `T`, not even as a written type argument, because the type exists only after generation.
- **To require a generic wrapper such as `Transaction<T>`, name the type that it provides:** `[Pre<TransactionScope>]` on the record, see [resources](resources.md). `[Pre<Wrapper>]` itself works only for a wrapper that is not generic.

## Share steps between projects

Steps in a class library work like steps in the same project. Foam stores the contract of each step in the compiled assembly: its errors, its `[Pre]` and `[Post]` conditions and its `[Scoped]` resources. The build of the project that calls a step checks against that contract.

- **Make the steps public, and every type they mention too:** inputs, values, errors, facts and resources. An error that is less visible than its step is [FOAM222](../diagnostics/foam222.md).
- **Import the factories where you call them:** `global using static Billing.Steps;` in the calling project, next to the one for its own namespace. Add `using Billing;` for the types and for the method form of a wrapper.
- **Two namespaces with the same step name:** qualify the call as `Billing.Steps.GetInvoiceById(id)`, or the build reports [FOAM202](../diagnostics/foam202.md).
- **Register the services that the library's leaves need** in the host. `ValidateOnStart()` in the host also covers referenced projects, see [running](running.md).
- **Put shared wrappers, such as `Transaction<T>`, in the project that owns the resource.** Every use case then opens it the same way.

## Run it

```csharp
// Program.cs
using Microsoft.Extensions.DependencyInjection;
using Projects;

var log = new AuditLog();
var cache = new Cache { Entries = { ["project 7"] = new Project(7, "Cached", false) } };
await using var services = new ServiceCollection().AddSingleton<ProjectStore>().AddSingleton(log).AddSingleton(cache).BuildServiceProvider();
var executor = new StepExecutor(services);

foreach (var id in new[] { 1, 2 })
{
    Console.WriteLine(await executor.ExecuteAsync(RenameAudited(id, "Launch")) switch
    {
        string name => $"Renamed to {name}",
        ProjectNotFound missing => $"Project {missing.Id} is missing",
        AccessDenied denied => $"Project {denied.Id} is read-only"
    });
}

Console.WriteLine($"Audit: {string.Join(", ", log.Entries)}");
Console.WriteLine((await executor.ExecuteAsync(GetProjectCached(7))).Value.Name);
Console.WriteLine((await executor.ExecuteAsync(GetProjectCached(2))).Value.Name);

var direct = await executor.ExecuteAsync(Audited(RenameProject(2, "Launch"), "direct"));
Console.WriteLine(direct.IsOk ? direct.Value.Name : $"Failed: {direct.Error.Value}");
Console.WriteLine(await executor.ExecuteAsync(NameOf(GetProjectById(3))) switch
{
    string name => name,
    Failure failure => $"Failed: {failure.Value}"
});
```

```text
Renamed to Launch
Project 2 is read-only
Audit: rename 1
Cached
Locked
Failed: AccessDenied { Id = 2 }
Failed: ProjectNotFound { Id = 3 }
```
