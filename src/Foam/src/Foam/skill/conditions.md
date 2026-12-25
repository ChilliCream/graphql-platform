# Conditions

Read [SKILL.md](SKILL.md) first. This page adds steps to its `Projects` project. For depth, see the [conditions guide](../conditions/index.md).

A **fact** is a condition that a check has proved for one value, named by an empty class such as `Writable`. The build tracks facts through the plan and reports [FOAM401](../diagnostics/foam401.md) when a step needs a fact that is missing on some path. The check itself runs with the plan.

## Declare a fact

| Declaration | Meaning |
|---|---|
| `[Post<Writable>] Project Project` on an input | When this step succeeds, the input it received is `Writable`. |
| `[Pre<Writable>] Project Project` on an input | The caller must have proved `Writable` for this value. |
| `[return: Post<Tracked>]` on `Execute` | The value that this step returns is `Tracked`. |
| `[Pre<TransactionScope>]` on the record | Every call of the step must be inside a `Provide` of a `TransactionScope`, directly or through a [wrapper](wrappers.md). [Resources](resources.md) has an example. |

Foam trusts the `Post` of a leaf, so the leaf must contain the real check. Test that check with a value that passes and one that fails, see [testing](testing.md). Foam proves the `Post` of a composition from the steps it calls.

## Put the check in the use case that writes

Load the value, check it, and use one name for it from the check to the write. `RenameProject` in SKILL.md does this with a query. This use case does it with methods:

```csharp
// ArchiveProject.cs
namespace Projects;

public sealed class ProjectArchive
{
    public List<Project> Projects { get; } = [];
}

[Step]
public readonly partial record struct Archive([Pre<Writable>] Project Project)
{
    private void Execute(ProjectArchive archive) => archive.Projects.Add(Project);
}

[Step]
public sealed partial record ArchiveProject(int Id)
{
    private IStep<Project> Execute()
        => GetProjectById(Id)
            .Do(project => CanWrite(project))
            .Do(project => Archive(project));
}

// ArchiveProject returns the project it checked, so its caller needs no second check.
[Step]
public sealed partial record ArchiveAndRename(int Id, string Name)
{
    private IStep<Project> Execute() => ArchiveProject(Id).Then(project => Rename(project, Name));
}
```

A leaf that produces a value with a condition can promise it on the return value:

```csharp
// CreateProject.cs
namespace Projects;

[Step]
public readonly partial record struct CreateProject(int Id, string Name)
{
    [return: Post<Writable>]
    private Project Execute() => new(Id, Name, true);
}

[Step]
public sealed partial record CreateArchivedProject(int Id, string Name)
{
    private IStep<Project> Execute() => CreateProject(Id, Name).Do(project => Archive(project));
}
```

## Keep the fact on the way to the write

| What happens after the check | Is the fact still there? |
|---|---|
| The same name is used in a later clause or lambda | Yes |
| A copy: `let copy = project`, a `var` pattern, or an upcast such as `(IProject)project` | Yes, on both names |
| `CanWrite(project).MapError(...)` | Yes, because an error still ends the plan |
| A composition returns the checked value | Yes, for its caller |
| A new value: `project with { ... }`, a second lookup, the result of a write | No. Name the new value and check that name. |
| The name is assigned, or passed by `ref` or `out`, anywhere in `Execute` | No, not even after another check. Compute the new value under a new name. |
| An `OrElse` arm turns the failed check into `Ok()` | No. Let the error pass, or replace it with `MapError`. |
| Only one branch runs the check, or the check is under `When`: `CanWrite(project).When(condition)` skips the check and succeeds when `condition` is false | No. Check on every branch that leads to the write. |
| The check ran in the body of `ForEach` | Only until the end of that iteration |
| The check ran in a branch of `WhenAll` | Not in the other branches. After the group succeeds, yes. |
| The check ran in a step of `Validate` | Not in the other steps, also not in a later one. After the group succeeds, yes. |

Each step below loses the fact:

```csharp
// Wrong.cs
namespace Projects;

// Wrong: FOAM401. Nothing checks the project.
[Step]
public sealed partial record RenameUnchecked(int Id, string Name)
{
    private IStep<Project> Execute() => GetProjectById(Id).Then(project => Rename(project, Name));
}

// Wrong: FOAM401. The check covers `first`, and the write uses `second`.
[Step]
public sealed partial record RenameOther(int FirstId, int SecondId, string Name)
{
    private IStep<Project> Execute()
        => from first in GetProjectById(FirstId)
           from second in GetProjectById(SecondId)
           where CanWrite(first)
           from renamed in Rename(second, Name)
           select renamed;
}

// Wrong: FOAM401. The handler continues after a failed check.
[Step]
public sealed partial record RenameAnyway(int Id, string Name)
{
    private IStep<Project> Execute()
        => from project in GetProjectById(Id)
           where CanWrite(project).OrElse(error => error switch { AccessDenied => Ok(), _ => error })
           from renamed in Rename(project, Name)
           select renamed;
}

// Wrong: FOAM401. The check is skipped when `Strict` is false.
[Step]
public sealed partial record RenameWhenStrict(int Id, string Name, bool Strict)
{
    private IStep<Project> Execute()
        => from project in GetProjectById(Id)
           where CanWrite(project).When(Strict)
           from renamed in Rename(project, Name)
           select renamed;
}
```

To write a changed value, give it a name and check that name:

```csharp
// RenameTwice.cs
namespace Projects;

[Step]
public sealed partial record RenameTwice(int Id, string First, string Second)
{
    private IStep<Project> Execute()
        => from project in GetProjectById(Id)
           where CanWrite(project)
           from renamed in Rename(project, First)
           where CanWrite(renamed)
           from again in Rename(renamed, Second)
           select again;
}
```

## Fix what the build reports

- [FOAM401](../diagnostics/foam401.md): a path reaches the step without the check. Add the check on that path, with the name the step receives.
- [FOAM402](../diagnostics/foam402.md): a composition declares a `Post` that one of its paths does not prove. Run the check on that path.
- [FOAM403](../diagnostics/foam403.md): no step proves the fact. Write a `Can<Verb>` leaf with a `[Post<...>]` input.
- [FOAM404](../diagnostics/foam404.md): the check receives an expression. Name the value first, for example with `let`.

Foam checks the plan, not the data. If a value can change between the check and the write, let the write detect it and return an error such as `ProjectChanged`.
