# Fix a FOAM diagnostic

Read [SKILL.md](SKILL.md) first. The wrong examples on this page add files to its `ProjectTracker` project. The [catalog](../diagnostics/index.md) lists every id, and each id has a page of its own.

The diagnostic is the fastest feedback there is: build after every step you write, and fix the first FOAM id before anything else. Foam generates less code for a step that it rejects, so the same mistake can also produce C# errors where that step or its result is used. They go away with the FOAM error.

**A build reports in two rounds, so rebuild until it is clean.** While any step has an error of the first round, `dotnet build` prints nothing of the second, not even its warnings:

- First round: most FOAM ids, such as FOAM201, FOAM211, FOAM212, FOAM221, FOAM222, FOAM308 and FOAM310.
- Second round: FOAM205, FOAM207, FOAM208, FOAM209, FOAM220, FOAM227, FOAM230, FOAM301, FOAM307, FOAM410, FOAM504 and FOAM604, FOAM107 for a type that the generated `Error` hides, FOAM206 for a member that hides a step, FOAM210 for a step in another namespace that takes the arguments, and the C# errors, such as CS0029 and CS8121.

## Find the page of an id

1. Read the message. It has up to five parts in a fixed order: what is wrong and where, what Foam found, the edit to make with names from your code, what not to do, and the page.
2. Open the page of the id, such as `diagnostics/foam401.md`, in the docs that are installed with the package. They match the compiler that reported the id. `dotnet msbuild -getProperty:FoamDocsPath` prints their folder, and `dotnet build -v:n` prints it after `Foam docs:`. If neither prints a folder, look in `foam/<version>/docs/` under the folder that `dotnet nuget locals global-packages --list` names.
3. Find the heading on that page that matches your code, and apply its fix.
4. Rebuild. Done means the id is gone, the check or error that it protects is still in the plan, and a test covers the case.

`NoWarn`, `.editorconfig`, `#pragma warning disable` and `[SuppressMessage]` can switch off a Foam warning, but never a Foam error. Test exceptions to a business rule in the `bool` method that proves the condition. For a required scope, use `Provide` around the call.

The warning [FOAM701](../diagnostics/foam701.md) means that the build ran without analyzers and skipped errors such as FOAM205, FOAM207, FOAM209, FOAM301 and FOAM504, so build again with `-p:RunAnalyzers=true` before you call the code clean.

The error [FOAM702](../diagnostics/foam702.md) means that `LangVersion` is older than C# 15, so Foam generated no step of the project. Remove `LangVersion` from the project file or `Directory.Build.props`, and do not change the steps.

## Match what you wrote

| You wrote                                                                                                                                                                | Id                                                                                                                              | Write                                                                                                           |
| ------------------------------------------------------------------------------------------------------------------------------------------------------------------------ | ------------------------------------------------------------------------------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------- |
| A step that is a class, not `partial`, nested in a non-partial class, or a `record struct` without `readonly`                                                            | [FOAM101](../diagnostics/foam101.md)                                                                                            | A `sealed partial record` or `readonly partial record struct` inside partial classes or at the top level        |
| A non-private step inside another step                                                                                                                                   | [FOAM101](../diagnostics/foam101.md)                                                                                            | Declare it `private` and use `new`, or move a shared step to the group.                                         |
| No `Execute`, two of them, or a composition whose `Execute` takes parameters                                                                                             | [FOAM102](../diagnostics/foam102.md), [FOAM103](../diagnostics/foam103.md)                                                      | One `Execute`, no arguments in a composition. For CS0104 on `Result<T>`, see [imports](hotchocolate.md).        |
| A second constructor, an own property for an input, or `new Step { Input = ... }`                                                                                        | [FOAM104](../diagnostics/foam104.md), [FOAM215](../diagnostics/foam215.md)                                                      | Positional inputs only, set through the constructor or grouped factory                                          |
| An input or member named `Plan`, `Result`, `RunAsync`, or `Error` on a step that can fail or a wrapper that is not generic                                               | [FOAM107](../diagnostics/foam107.md)                                                                                            | Another name, such as `Reason`                                                                                  |
| Your own type `Error` by its short name in such a step, where it means the generated `Error`                                                                             | [FOAM107](../diagnostics/foam107.md)                                                                                            | The full name from the message, such as `global::ProjectTracker.Error`                                          |
| A `public` or `internal` `Execute`                                                                                                                                       | [FOAM209](../diagnostics/foam209.md)                                                                                            | `private`                                                                                                       |
| An unknown step call                                                                                                                                                     | [FOAM210](../diagnostics/foam210.md)                                                                                            | Check the group, spelling and namespace import.                                                                 |
| An ambiguous call                                                                                                                                                        | [FOAM202](../diagnostics/foam202.md)                                                                                            | Qualify the group, for example `Projects.GetById(id)`.                                                          |
| A method or property of the composition with the name of a step or of an operation such as `Validate`                                                                    | [FOAM206](../diagnostics/foam206.md), or [FOAM201](../diagnostics/foam201.md) whose message says that C# finds the member first | Rename the member, or qualify the call: `Projects.CanWrite(x)`, `Flow.Validate(...)`                            |
| A non-private method or a method on another type returns work for the plan                                                                                               | [FOAM212](../diagnostics/foam212.md)                                                                                            | Use a private `IStep<T>` or `Result<T>` method on this record, or a [step](SKILL.md#cut-steps-for-reuse).       |
| A private `IStep<T>` method recurses, takes a step or a reference, uses a wrapper child, has a conflicting name, or is called outside its plan                           | [FOAM231](../diagnostics/foam231.md)                                                                                            | Follow the message. Call the method in `Execute` or in another private `IStep<T>` method the plan runs.         |
| An error or another type that is less visible than the step that uses it, such as an `internal` error of a `public` step                                                 | [FOAM222](../diagnostics/foam222.md)                                                                                            | A type that is at least as visible as the step                                                                  |
| A method, a block or a conditional in `IfNull`                                                                                                                           | [FOAM229](../diagnostics/foam229.md)                                                                                            | `IfNull(() => Error(new X()))`                                                                                  |
| Branches with different steps, or a step next to `Error(...)`                                                                                                            | [FOAM230](../diagnostics/foam230.md)                                                                                            | Wrap the step named by the message in `Ok(...)`.                                                                |
| The same type as the value and as an error of a step                                                                                                                     | [FOAM311](../diagnostics/foam311.md)                                                                                            | A record of its own for the error                                                                               |
| A leaf that returns a `Result<T>` Foam cannot read                                                                                                                       | [FOAM301](../diagnostics/foam301.md)                                                                                            | Return `Ok(...)`, `Error(...)` or call a private `Result<T>` method on the same record.                         |
| A missing check, a failed handler or a resource without a scope                                                                                                          | FOAM3xx, FOAM4xx, FOAM5xx                                                                                                       | See [recovery](recovery.md), [conditions](conditions.md), [resources](resources.md) and [wrappers](wrappers.md) |
| A Mocha message that does not fit its step                                                                                                                               | FOAM601 to FOAM603                                                                                                              | See [Mocha](mocha.md)                                                                                           |
| A method outside of a step with the name of the step it returns, such as `RenameProject RenameProject(int id, string name) => RenameProject(id, name)`. It calls itself. | [FOAM604](../diagnostics/foam604.md)                                                                                            | Construct the operation with `new RenameProject(id, name)`                                                      |

| Hot Chocolate resolver            | Diagnostic                           | Fix                                      |
| --------------------------------- | ------------------------------------ | ---------------------------------------- |
| A resolver step without a value   | [FOAM606](../diagnostics/foam606.md) | Return the changed object or its ID      |
| A resolver that hides its step    | [FOAM607](../diagnostics/foam607.md) | A method returning one non-generic step  |

The shapes below are what a composition most often gets wrong. Each one hides a step from the plan.

```csharp
// Wrong.cs
namespace ProjectTracker;

// Wrong: FOAM211. A composition is one expression. Compute in a `let` clause or in `Map`, or move the statement to a leaf.
[Step]
public sealed partial record RenameTrimmed(int Id, string Name)
{
    private IStep<Project> Execute()
    {
        var trimmed = Name.Trim();
        return new RenameProject(Id, trimmed);
    }
}

// Wrong: FOAM212. Make Load private or move shared work to a grouped step.
[Step]
public sealed partial record GetProjectName(int Id)
{
    private IStep<string> Execute() => Load().Map(project => project.Name);

    internal IStep<Project> Load() => Projects.GetById(Id);
}

// Wrong: FOAM221 and CS0029. This is the list's own ForEach. Write ForEach(Ids, id => new RenameProject(id, Name)).
[Step]
public sealed partial record RenameEach(List<int> Ids, string Name)
{
    private IStep<Unit> Execute() => Ids.ForEach(id => new RenameProject(id, Name));
}

// A build prints FOAM211, FOAM212 and FOAM221 for the steps above, and the ids below when those are fixed.

// Wrong: FOAM205. `Map` computes a value, so the check is created and never runs. Use `Do`, `Then`, `where` or `from`.
[Step]
public sealed partial record CheckProject(int Id)
{
    private IStep<Projects.CanWrite> Execute() => Projects.GetById(Id).Map(project => Projects.CanWrite(project));
}

// Wrong: FOAM208. `Do` keeps the value before it, so the renamed project is lost. Use `Then`.
[Step]
public sealed partial record RenameQuietly(int Id, string Name)
{
    private IStep<Project> Execute()
        => Projects.GetById(Id).Do(project => Projects.CanWrite(project)).Do(project => Projects.Write.Rename(project, Name));
}

// Wrong: FOAM207. Nothing runs while the plan is built. Let the plan run the step.
[Step]
public sealed partial record RenameNow(int Id, string Name, IStepExecutor Executor)
{
    private IStep<Project> Execute() => Ok(Executor.ExecuteAsync(Projects.GetById(Id)).AsTask().Result.Value);
}
```

For [FOAM410](../diagnostics/foam410.md), call the guarded step in a composition that establishes its conditions. In an isolated test, name each condition with `Assume<TCondition>()`, see [testing](testing.md).

For [FOAM411](../diagnostics/foam411.md), check the lookup result on every successful path, even if you return only one field. If the check already runs elsewhere, find the value it covers:

1. The caller checks the returned record: put `[return: Requires<Authorized>]` on the operation's `Execute`. This covers only what it returns. Check inside a message, endpoint or resolver instead.
2. A checked parent covers the record: pass the parent to the lookup with `[Requires<Authorized>]`. Move a later check ahead of the lookup only if the errors stay the same.
3. A background job runs as the system: prove `Authorized` in a step such as `Authorization.TrustSystem(task)` used only there.
4. If none fits and the lookup does not require a check of its own, remove the attribute. Follow the [lookup rule](conditions.md) rather than adding a second check or a duplicate lookup.

A leaf has fewer rules, because its body is plain C#. These are the ones that the build checks:

```csharp
// WrongLeaf.cs
namespace ProjectTracker;

internal sealed record ProjectArchived(int Id);

public static partial class Projects
{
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
}
```

## Treat warnings as defects

Foam reports these as warnings, and each one means that the code does not do what it says. Fix them as you fix errors, and do not suppress them.

| Id                                   | The code                                                                                                               | Write                                                                |
| ------------------------------------ | ---------------------------------------------------------------------------------------------------------------------- | -------------------------------------------------------------------- |
| [FOAM208](../diagnostics/foam208.md) | `Do` with a step that returns a value                                                                                  | `Then`, or a step that returns no value                              |
| [FOAM220](../diagnostics/foam220.md) | `items.Select(item => Projects.GetById(item))` in a composition                                                        | `ForEach(items, item => Projects.GetById(item))`                     |
| [FOAM226](../diagnostics/foam226.md) | `ParallelForEach` with a body in which nothing waits                                                                   | `ForEach`                                                            |
| [FOAM304](../diagnostics/foam304.md) | `.OrElse(fallback)` without a `switch`                                                                                 | A `switch` that names the errors it handles                          |
| [FOAM309](../diagnostics/foam309.md) | `OrElse` or `MapError` on a step that cannot fail                                                                      | Remove the handler                                                   |
| [FOAM312](../diagnostics/foam312.md) | `Validate` of steps of which none can fail                                                                             | `from` clauses, or `WhenAll`                                         |
| [FOAM313](../diagnostics/foam313.md) | `Retry` for an error that the step cannot have                                                                         | Remove it, or put it on the step that has the error                  |
| [FOAM409](../diagnostics/foam409.md) | `[Proves<...>]` on an input of a leaf that returns a `bool`, without `When`                                            | `When = true` if the answer decides, see [conditions](conditions.md) |
| [FOAM512](../diagnostics/foam512.md) | Steps that overlap and share one `[Scoped]` resource                                                                   | One resource for each branch or item, or steps in sequence           |
| [FOAM608](../diagnostics/foam608.md) | A Hot Chocolate resolver whose step has a value or an error type that this project does not reference or cannot access | A reference to the assembly from the message, or a `public` type     |

To make the build fail on them, add the ids to `<WarningsAsErrors>` in the project file. An arm of a handler for an error that the step does not have is no warning: it is the C# error CS8121. Remove the arm.

## Read a FOAM exception

At run time, Foam reports misuse with an exception whose message starts with the id in brackets, such as `[FOAM904]`. `exception.Data["foam.code"]` holds the id, and `exception.Data["foam.docs"]` the page.

| Id                                                                         | Thrown when                                                                                                                                                                                                                               | Fix                                                                          |
| -------------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ---------------------------------------------------------------------------- |
| [FOAM902](../diagnostics/foam902.md), [FOAM903](../diagnostics/foam903.md) | Code reads `Value` of a failed plain `Result<T>`, or `Error` of a successful one. The result of a named step has no id here: its `Value` throws "The step failed. Read Error, or check IsOk first.", and its `Error` is empty on success. | Check `IsOk` first, or `switch` over the result, see [running](running.md)   |
| [FOAM904](../diagnostics/foam904.md)                                       | A leaf needs a service that the executor's provider does not have                                                                                                                                                                         | Register the service, or pass a provider to `new StepExecutor(services)`     |
| [FOAM905](../diagnostics/foam905.md)                                       | A leaf needs a `[Scoped]` resource and runs outside of the scope                                                                                                                                                                          | Run the composition that opens the scope, see [resources](resources.md)      |
| [FOAM927](../diagnostics/foam927.md)                                       | A recursive composition is too deep                                                                                                                                                                                                       | Look for a cycle in the data, or use a leaf that loops                       |
| [FOAM928](../diagnostics/foam928.md), [FOAM929](../diagnostics/foam929.md) | `ValidateOnStart()` found a missing service, or could not check                                                                                                                                                                           | Register the service in the host, see [running](running.md)                  |
| [FOAM917](../diagnostics/foam917.md), [FOAM923](../diagnostics/foam923.md) | A cleanup threw after its body failed, or was canceled after its body succeeded                                                                                                                                                           | Fix the cleanup. It must not fail and must not use the token of the request. |

The other FOAM9xx ids are rarer, and most concern the experimental plan model or a hand-written step. The [catalog](../diagnostics/index.md#runtime-errors) lists them.
