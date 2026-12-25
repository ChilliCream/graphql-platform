# Fix a FOAM diagnostic

Read [SKILL.md](SKILL.md) first. The wrong examples on this page add files to its `Projects` project. The [catalog](../diagnostics/README.md) lists every id, and each id has a page of its own.

The diagnostic is the fastest feedback there is: build after every step you write, and fix the first FOAM id before anything else. Foam generates less code for a step that it rejects, so the same mistake can also produce C# errors where that step or its result is used. They go away with the FOAM error.

**A build reports in two rounds, so rebuild until it is clean.** While any step has an error of the first round, `dotnet build` prints nothing of the second, not even its warnings:

- First round: most FOAM ids, such as FOAM201, FOAM211, FOAM212, FOAM221, FOAM222, FOAM308 and FOAM310.
- Second round: FOAM205, FOAM207, FOAM208, FOAM209, FOAM220, FOAM227, FOAM301, FOAM307 and FOAM504, FOAM206 for a member that hides a step, and the C# errors, such as CS0029 and CS8121.

## Find the page of an id

1. Read the message. It has up to five parts in a fixed order: what is wrong and where, what Foam found, the edit to make with names from your code, what not to do, and the page.
2. Open `diagnostics/<ID>.md` in the docs that are installed with the package. They match the compiler that reported the id. `dotnet msbuild -getProperty:FoamDocsPath` prints their folder, and `dotnet build -v:n` prints it after `Foam docs:`. If neither prints a folder, look in `foam/<version>/docs/` under the folder that `dotnet nuget locals global-packages --list` names.
3. Find the heading on that page that matches your code, and apply its fix.
4. Rebuild. Done means the id is gone, the check or error that it protects is still in the plan, and a test covers the case. An id below FOAM100 comes from an older compiler: the catalog maps it to the new id.

## Match what you wrote

| You wrote | Id | Write |
|---|---|---|
| A step that is a class, not `partial`, nested in a type, or a `record struct` without `readonly` | [FOAM101](../diagnostics/FOAM101.md) | A top-level `sealed partial record` or `readonly partial record struct` |
| No `Execute`, two of them, or a composition whose `Execute` takes parameters | [FOAM102](../diagnostics/FOAM102.md), [FOAM103](../diagnostics/FOAM103.md) | One `Execute`. A composition takes no parameters: a service belongs on the leaf that uses it. |
| A second constructor, an own property for an input, or `new Step { Input = ... }` | [FOAM104](../diagnostics/FOAM104.md), [FOAM215](../diagnostics/FOAM215.md) | Positional inputs only, set through the factory |
| An input or member named `Plan`, `Result`, `RunAsync`, or `Error` on a step that can fail or a wrapper that is not generic | [FOAM107](../diagnostics/FOAM107.md) | Another name, such as `Reason` |
| A `public` or `internal` `Execute` | [FOAM209](../diagnostics/FOAM209.md) | `private` |
| A step call that Foam does not know: a typing error, or no `using static <Namespace>.Steps;` | [FOAM210](../diagnostics/FOAM210.md) | The name from the message, or the import |
| A step name that exists in two imported namespaces | [FOAM202](../diagnostics/FOAM202.md) | `Projects.Steps.GetProjectById(id)` |
| A method or property of the composition with the name of a step or of an operation such as `Validate` | [FOAM206](../diagnostics/FOAM206.md), or [FOAM201](../diagnostics/FOAM201.md) whose message says that C# finds the member first | Rename the member, or qualify the call: `Steps.CanWrite(x)`, `Flow.Validate(...)` |
| A helper method that returns a step | [FOAM212](../diagnostics/FOAM212.md), or FOAM201 whose message quotes your helper call, such as `cannot compose 'Load()'` | Write the steps of the helper at the call, or make the helper a composition and call its factory. The leaf that this FOAM201 message suggests does not fit a helper. |
| An error or another type that is less visible than the step that uses it, such as an `internal` error of a `public` step | [FOAM222](../diagnostics/FOAM222.md) | A type that is at least as visible as the step |
| The same type as the value and as an error of a step | [FOAM311](../diagnostics/FOAM311.md) | A record of its own for the error |
| A leaf that returns a `Result<T>` from a variable, a helper or another call | [FOAM301](../diagnostics/FOAM301.md) | `Ok(...)` or `Error(new X(...))` on each `return` |
| A missing check, a failed handler or a resource without a scope | FOAM3xx, FOAM4xx, FOAM5xx | See [recovery](recovery.md), [conditions](conditions.md), [resources](resources.md) and [wrappers](wrappers.md) |
| A Mocha message that does not fit its step | FOAM6xx | See [Mocha](mocha.md) |

The shapes below are what a composition most often gets wrong. Each one hides a step from the plan.

```csharp
// Wrong.cs
namespace Projects;

// Wrong: FOAM211. A composition is one expression. Compute in a `let` clause or in `Map`, or move the statement to a leaf.
[Step]
public sealed partial record RenameTrimmed(int Id, string Name)
{
    private IStep<Project> Execute()
    {
        var trimmed = Name.Trim();
        return RenameProject(Id, trimmed);
    }
}

// Wrong: FOAM201 and FOAM206. Foam cannot look into a helper method. A build prints FOAM201 alone, with 'Load()' in
// its message. Write the steps of the helper here, or make the helper a composition and call its factory.
[Step]
public sealed partial record GetProjectName(int Id)
{
    private IStep<string> Execute() => Load().Map(project => project.Name);

    private IStep<Project> Load() => GetProjectById(Id);
}

// Wrong: FOAM221 and CS0029. This is the list's own ForEach. Write ForEach(Ids, id => RenameProject(id, Name)).
[Step]
public sealed partial record RenameEach(List<int> Ids, string Name)
{
    private IStep<Unit> Execute() => Ids.ForEach(id => RenameProject(id, Name));
}

// A build prints FOAM211, FOAM201 and FOAM221 for the steps above, and the ids below when those are fixed.

// Wrong: FOAM205. `Map` computes a value, so the check is created and never runs. Use `Do`, `Then`, `where` or `from`.
[Step]
public sealed partial record CheckProject(int Id)
{
    private IStep<CanWrite> Execute() => GetProjectById(Id).Map(project => CanWrite(project));
}

// Wrong: FOAM208. `Do` keeps the value before it, so the renamed project is lost. Use `Then`.
[Step]
public sealed partial record RenameQuietly(int Id, string Name)
{
    private IStep<Project> Execute()
        => GetProjectById(Id).Do(project => CanWrite(project)).Do(project => Rename(project, Name));
}

// Wrong: FOAM207. Nothing runs while the plan is built. Call the factory and let the plan run the step.
[Step]
public sealed partial record RenameNow(int Id, string Name, IStepExecutor Executor)
{
    private IStep<Project> Execute() => Ok(Executor.ExecuteAsync(GetProjectById(Id)).AsTask().Result.Value);
}
```

A leaf has fewer rules, because its body is plain C#. These are the ones that the build checks:

```csharp
// WrongLeaf.cs
namespace Projects;

internal sealed record ProjectArchived(int Id);

// Wrong: FOAM222. The error is internal and the step is public. Make ProjectArchived public.
[Step]
public readonly partial record struct CanArchive(Project Project)
{
    private Result<Unit> Execute() => Project.IsWritable ? Ok() : Error(new ProjectArchived(Project.Id));
}

// A build prints FOAM222 for the step above, and the ids below when it is fixed.

// Wrong: FOAM301. Foam reads the errors from the returns. Return Ok(...) or Error(new X(...)) on each path.
[Step]
public readonly partial record struct FindProject(int Id)
{
    private Result<Project> Execute(ProjectStore store)
    {
        Result<Project> result = store.Find(Id) is { } project ? Ok(project) : Error(new ProjectNotFound(Id));
        return result;
    }
}

// Wrong: FOAM209. Only Foam calls Execute.
[Step]
public readonly partial record struct CountProjects(int[] Ids)
{
    public int Execute() => Ids.Length;
}
```

## Treat warnings as defects

Foam reports these as warnings, and each one means that the code does not do what it says. Fix them as you fix errors, and do not suppress them.

| Id | The code | Write |
|---|---|---|
| [FOAM208](../diagnostics/FOAM208.md) | `Do` with a step that returns a value | `Then`, or a step that returns no value |
| [FOAM220](../diagnostics/FOAM220.md) | `items.Select(item => Step(item))` in a composition | `ForEach(items, item => Step(item))` |
| [FOAM226](../diagnostics/FOAM226.md) | `ParallelForEach` with a body in which nothing waits | `ForEach` |
| [FOAM304](../diagnostics/FOAM304.md) | `.OrElse(fallback)` without a `switch` | A `switch` that names the errors it handles |
| [FOAM309](../diagnostics/FOAM309.md) | `OrElse` or `MapError` on a step that cannot fail | Remove the handler |
| [FOAM312](../diagnostics/FOAM312.md) | `Validate` of steps of which none can fail | `from` clauses, or `WhenAll` |
| [FOAM313](../diagnostics/FOAM313.md) | `Retry` for an error that the step cannot have | Remove it, or put it on the step that has the error |
| [FOAM512](../diagnostics/FOAM512.md) | Steps that overlap and share one `[Scoped]` resource | One resource for each branch or item, or steps in sequence |

To make the build fail on them, add the ids to `<WarningsAsErrors>` in the project file. An arm of a handler for an error that the step does not have is no warning: it is the C# error CS8121. Remove the arm.

## Read a FOAM exception

At run time, Foam reports misuse with an exception whose message starts with the id in brackets, such as `[FOAM904]`. `exception.Data["foam.code"]` holds the id, and `exception.Data["foam.docs"]` the page.

| Id | Thrown when | Fix |
|---|---|---|
| [FOAM902](../diagnostics/FOAM902.md), [FOAM903](../diagnostics/FOAM903.md) | Code reads `Value` of a failed plain `Result<T>`, or `Error` of a successful one. The result of a named step has no id here: its `Value` throws "The step failed. Read Error, or check IsOk first.", and its `Error` is empty on success. | Check `IsOk` first, or `switch` over the result, see [running](running.md) |
| [FOAM904](../diagnostics/FOAM904.md) | A leaf needs a service that the executor's provider does not have | Register the service, or pass a provider to `new StepExecutor(services)` |
| [FOAM905](../diagnostics/FOAM905.md) | A leaf needs a `[Scoped]` resource and runs outside of the scope | Run the composition that opens the scope, see [resources](resources.md) |
| [FOAM927](../diagnostics/FOAM927.md) | A recursive composition is too deep | Look for a cycle in the data, or use a leaf that loops |
| [FOAM928](../diagnostics/FOAM928.md), [FOAM929](../diagnostics/FOAM929.md) | `ValidateOnStart()` found a missing service, or could not check | Register the service in the host, see [running](running.md) |
| [FOAM917](../diagnostics/FOAM917.md), [FOAM923](../diagnostics/FOAM923.md) | A cleanup threw after its body failed, or was canceled after its body succeeded | Fix the cleanup. It must not fail and must not use the token of the request. |

The other FOAM9xx ids are rarer, and most concern the experimental plan model or a hand-written step. The [catalog](../diagnostics/README.md#foam9xx-runtime-errors) lists them.
