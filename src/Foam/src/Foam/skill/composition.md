# Branches, loops, groups and recursion

A [composition](../composition/index.md) returns one expression from `Execute`. The examples use the `ProjectTracker` model from [SKILL.md](SKILL.md).

- Answer one question per line. Combine permission checks in `CanRename`. Use `Check<Condition>` for input validation alone. Keep shared condition types next to the steps that use them, not in one operation's file.
- Load a value used only once in the step that needs it. End with `select Projects.Write.Rename(project, Name)`. Name a result only if another line reads it.
- Keep one step per arm inline. Name a longer branch with a private `IStep<T>` method or a shared step. Split a branch before casting to `IStep<T>`. Throw in a leaf, not in a branch of an operation ([FOAM201](../diagnostics/foam201.md)).

## Private methods

Use a [private method](../writing-steps.md#name-a-part-with-a-private-method) for a calculation or part of the plan. For a lookup that needs a service or `await` in just one operation, [nest a private leaf](../writing-steps.md#keep-a-lookup-inside-the-operation) inside it and use `new`. Put shared steps in the group. A helper on another type cannot supply a plan ([FOAM212](../diagnostics/foam212.md)).

- `Result<T>`: plain C# with statements, no step calls or proofs. Foam reads errors from `Error(...)`. Run the result with `from`; `let` would keep it as data ([FOAM214](../diagnostics/foam214.md)).
- `IStep<T>`: one expression. Checks and scopes apply as if the body stood at the call. Declare no conditions. Call it only in the plan ([FOAM231](../diagnostics/foam231.md)). It cannot call itself or the operation. Write [recursive calls](../composition/for-each.md#recursion) in `Execute`.
- Replace and trace the steps inside, not the method. Count its body at the first call. Each written step call has one number even if the method runs several times.

## Pick the shape

| The use case                                                              | Shape                                                            | Steps run                                                | Errors of the result                         |
| ------------------------------------------------------------------------- | ---------------------------------------------------------------- | -------------------------------------------------------- | -------------------------------------------- |
| A step needs the value or the check of an earlier one                     | `from` clauses, or `Then` and `Do`                               | In order. The first error ends the plan.                 | Each step's errors                           |
| The next step depends on a value                                          | A conditional or a `switch` inside `Then`, `from` or `select`    | The branch that matches                                  | The errors of all branches                   |
| A step that returns no value runs only sometimes                          | `When(condition, step)`                                          | The step, or nothing                                     | The step's errors                            |
| The same step for each item, in order                                     | `ForEach(items, item => ...)`                                    | One item after the other. The first error ends the loop. | The item step's errors                       |
| The same step for each item, and each waits for I/O                       | `ParallelForEach(items, item => ..., maxDegreeOfParallelism: n)` | Up to `n` at a time. An error cancels the others.        | The item step's errors                       |
| Two to four different steps that wait for I/O                             | `WhenAll(a, b)`                                                  | At the same time. An error cancels the others.           | Each step's errors                           |
| The caller should see every problem at once, such as the fields of a form | `Validate(a, b)`, two to eight steps                             | All of them, in order                                    | One `ValidationFailed` that holds all errors |
| The data is a tree                                                        | A composition that calls itself                                  | Until a branch returns without the call                  | Found by Foam                                |

## Branch on a value

A C# conditional or `switch` chooses which step runs. Put it in the lambda of `Then` or in a `from` or `select` clause.

```csharp
// Branches.cs
namespace ProjectTracker;
public sealed class Outbox
{
    public List<string> Messages { get; } = [];
}
public static partial class Projects
{
    [Step]
    public readonly partial record struct NotifyOwner(Project Project)
    {
        private void Execute(Outbox outbox) => outbox.Messages.Add($"{Project.Name} was renamed");
    }
}

[Step]
public sealed partial record RenameAndNotify(Project Project, string Name, bool Notify)
{
    private IStep<Project> Execute() => Projects.CanWrite(Project)
        .Then(_ => Projects.Write.Rename(Project, Name))
        .Do(renamed => When(Notify, Projects.NotifyOwner(renamed)));
}

[Step]
public sealed partial record RenameIfNeeded(int Id, string Name, bool Notify)
{
    private IStep<Project> Execute() => Projects.GetById(Id)
        .Then(project => project.Name == Name ? Ok(project) : new RenameAndNotify(project, Name, Notify));
}

[Step]
public sealed partial record RenameIfNeededQuery(int Id, string Name, bool Notify)
{
    private IStep<Project> Execute()
        => from project in Projects.GetById(Id)
           select project.Name == Name ? Ok(project) : new RenameAndNotify(project, Name, Notify);
}
```

- **Write the branches of `?:` and `switch` as plain steps.** A step can stand next to `Ok(value)`. If the arms have different types and none is an `Ok(value)`, wrap one step in `Ok(...)`, as [FOAM230](../diagnostics/foam230.md) says: `null => Ok(Projects.Write.Create(Id, Name)), _ => Error(new X())`.
- **When only `null` should fail, use `step.IfNull(() => Error(new X()))`.** Write the lambda inline and call `Error` directly. To choose between different errors, use a `switch` with `Ok(value)` to pass the value on and `Error(new X())` to fail.
- **A check in one arm proves nothing for the code after the branch.** A write after the branch needs the check on every arm, or after the branch. See [conditions](conditions.md).
- **`When(false, step)` skips the step and succeeds, but its inputs can still be computed.** It exists for steps that return no value, such as a notification. Never use it on a check.

## Call a grouped step

Use the group name even if only one group has that step: `Projects.CanWrite(project)` or `Initiatives.CanWrite(initiative)`. In `.Then(Projects.GetById)`, C# sees a nested type, not a method group (CS0119). Write `.Then(id => Projects.GetById(id))`.

## Run a step for each item, overlap steps, collect all errors

```csharp
// Groups.cs
using System.Collections.Immutable;
namespace ProjectTracker;
public sealed record InvalidId(string Text);
public sealed record InvalidName(string Text);
public static partial class Fields
{
    [Step]
    public readonly partial record struct ParseId(string Text)
    {
        private Result<int> Execute() => int.TryParse(Text, out var id) ? Ok(id) : Error(new InvalidId(Text));
    }
    [Step]
    public readonly partial record struct ParseName(string Text)
    {
        private Result<string> Execute() => Text.Trim() is { Length: > 0 } name ? Ok(name) : Error(new InvalidName(Text));
    }
}
[Step]
public sealed partial record RenameFromForm(string Id, string Name)
{
    private IStep<Project> Execute()
        => Validate(Fields.ParseId(Id), Fields.ParseName(Name)).Then((id, name) => new RenameProject(id, name));
}
[Step]
public sealed partial record GetProjects(int[] Ids)
{
    private IStep<ImmutableArray<Project>> Execute() => ForEach(Ids, id => Projects.GetById(id));
}
[Step]
public sealed partial record RenameAll(int[] Ids, string Name)
{
    private IStep<ImmutableArray<Project>> Execute()
        => ParallelForEach(Ids, id => new RenameProject(id, Name), maxDegreeOfParallelism: 4);
}
[Step]
public sealed partial record HaveSameName(int First, int Second)
{
    private IStep<bool> Execute()
        => WhenAll(Projects.GetById(First), Projects.GetById(Second)).Map((first, second) => first.Name == second.Name);
}
```

- **`ForEach` and `ParallelForEach` return the values in the order of the items**, as an `ImmutableArray<T>`. When the body returns no value, the loop returns `IStep<Unit>`. Prefer one leaf with one query when a loop would make one database call for each item.
- **Call `ForEach(items, ...)`, never `items.ForEach(...)` or `items.Select(...)`.** The list's own methods create steps and do not run them ([FOAM221](../diagnostics/foam221.md), [FOAM220](../diagnostics/foam220.md)).
- **`ParallelForEach` adds no threads.** It overlaps the time that the items wait. A body in which nothing waits runs one item at a time ([FOAM226](../diagnostics/foam226.md)): use `ForEach` there. Without `maxDegreeOfParallelism` the limit is the processor count, which is 1 on one CPU, so set it for I/O.
- **Items and branches that overlap share what they are given.** A `DbContext` from the service provider is one instance for all of them and is not safe for concurrent use, and the build cannot see it. Use `ForEach`, or [give each item its own](../composition/when-all.md#scoped-services-in-overlapping-steps). The build does see a shared `[Scoped]` resource ([FOAM512](../diagnostics/foam512.md)).
- **`WhenAll` and `Validate` return a tuple.** Take it apart with one lambda parameter for each value: `.Map((first, second) => ...)` or `.Then((id, name) => ...)`.
- **`Validate` is for steps that do not depend on each other.** After it, the errors of the steps inside are one `ValidationFailed`, and `failed.Errors` holds them as objects, in written order. A handler or a retry for one of those errors goes on the step inside.

## Call a composition from itself

```csharp
// Folders.cs
namespace ProjectTracker;
public sealed record Folder(string Name, Folder? Parent = null);
[Step]
public sealed partial record GetPath(Folder Folder)
{
    private IStep<string> Execute()
        => Fields.ParseName(Folder.Name)
            .Then(name => Folder.Parent is null ? Ok(name) : new GetPath(Folder.Parent).Map(path => $"{path}/{name}"));
}
```

- **Give the recursion a branch that returns without the call.** The build reports [FOAM203](../diagnostics/foam203.md) only when no path of the cycle can return or fail. `GetPath` without its `null` branch still builds, because `Fields.ParseName` can fail. So a clean build does not prove that a recursion ends: check the branch yourself. Foam finds the errors of the cycle, here `InvalidName`.
- **Data with a cycle or a very deep tree ends in the exception [FOAM927](../diagnostics/foam927.md).** When the data can be read as a flat list, prefer a leaf that loops.

## Know when a step is created

A factory creates a step without running it. Keep I/O in a leaf's `Execute`, not in arguments or constructors.

`source.Do(Projects.Write.Save(name))` reads `name` at the start. `source.Do(_ => Projects.Write.Save(name))` creates the step after `source` succeeds. Query clauses after the first create steps when reached. A branch or error handler creates only the chosen arm's step.

## Run it

```csharp
// Program.cs
using System.Collections.Immutable;
using Microsoft.Extensions.DependencyInjection;
using ProjectTracker;

var outbox = new Outbox();
await using var services = new ServiceCollection().AddSingleton<ProjectStore>().AddSingleton(outbox).BuildServiceProvider();
var executor = new StepExecutor(services);

Console.WriteLine(await executor.ExecuteAsync(new RenameFromForm("one", " ")) switch
{
    Project project => $"Renamed to {project.Name}",
    ValidationFailed failed => string.Join(" and ", failed.Errors),
    ProjectNotFound or AccessDenied => "Not renamed"
});
await executor.ExecuteAsync(new RenameIfNeeded(1, "Draft", Notify: true));
await executor.ExecuteAsync(new RenameIfNeeded(1, "Launch", Notify: true));
Console.WriteLine($"Messages: {string.Join(", ", outbox.Messages)}");
var projects = await executor.ExecuteAsync(new GetProjects([1, 2]));
Console.WriteLine(string.Join(", ", projects.Value.Select(project => project.Name)));
Console.WriteLine(await executor.ExecuteAsync(new RenameAll([1, 2], "Plan")) switch
{
    ImmutableArray<Project> all => $"Renamed {all.Length}",
    ProjectNotFound missing => $"Project {missing.Id} is missing",
    AccessDenied denied => $"Project {denied.Id} is read-only"
});
Console.WriteLine($"Same name: {(await executor.ExecuteAsync(new HaveSameName(1, 2))).Value}");
Console.WriteLine((await executor.ExecuteAsync(new GetPath(new Folder("specs", new Folder("docs"))))).Value);
```

```text
InvalidId { Text = one } and InvalidName { Text =   }
Messages: Launch was renamed
Launch, Locked
Project 2 is read-only
Same name: False
docs/specs
```
