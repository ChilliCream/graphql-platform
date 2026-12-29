# Conditions

Read [SKILL.md](SKILL.md) first. This page adds steps to its `Projects` project. For depth, see the [conditions guide](../conditions/index.md).

A **fact** is a condition that a check has proved for one value, named by an empty class such as `Writable`. The build reports [FOAM401](../diagnostics/foam401.md) when a path reaches a step without the fact. Run a composition that establishes the conditions of its steps. A guarded step that becomes runnable outside a composition is [FOAM410](../diagnostics/foam410.md).

## Declare a fact

| Declaration | Meaning |
|---|---|
| `[Proves<Writable>] Project Project` on a leaf that returns no `bool` | When the leaf succeeds, the input is `Writable`. Foam trusts the leaf, so test it. This also applies to generic checks like `RequirePermission<TProof>`. |
| `[Proves<Writable>(When = true)] Project Project` on an input of a leaf that returns a `bool` | The input is `Writable` only when the answer is `true`. Success alone proves nothing. |
| `[Proves<Writable>] this Project project` on an input of a plain method that returns a `bool` | The input is `Writable` when the answer is `true`. A method has no `When`. |
| `[Ensures<Writable>] Project Project` on an input of a composition | When the composition succeeds, the input is `Writable`. The build verifies this. |
| `[Requires<Writable>] Project Project` on an input | The caller must have proved `Writable` for this value. |
| `[return: Proves<Tracked>]` on `Execute` | The value that this leaf returns is `Tracked`. A composition declares `[return: Ensures<Tracked>]`. |
| `[Proves(nameof(T))]`, `[Requires(nameof(T))]` | The condition is the type argument for `T` in the call. |
| `[Requires<TransactionScope>]` on the record | Every call of the step must be inside a `Provide` of a `TransactionScope`, directly or through a [wrapper](wrappers.md). [Resources](resources.md) has an example. |

For a check like `CanWrite`, put `Proves` on the input of a private `bool` method like `IsWritable`. Foam trusts its `true` answer and verifies the `Ensures` guarantee on every successful path through the composition. [Test](testing.md) both answers. Use a `bool` leaf if the check needs a service or waits for I/O. `Ensures` is optional except in recursive compositions. It reports a missing check in the composition rather than at each call that relies on it. See [FOAM405](../diagnostics/foam405.md) for misplaced attributes.

**To compare two values, check one record that holds both.** Create it once, as in `let count = new MemberCount(current, limit)`, and pass `count` to the check and the write. Test `count.Current < count.Limit` in a `bool` method with `[Proves<BelowLimit>] MemberCount count`. For `Amount > 30`, name the condition `LargeOrder` and keep the `30` in the method.

C# does not accept a type parameter in `[Requires<T>]`, so a generic step names it with `nameof`. In the same way, one generic check proves many conditions: `RequirePermission<Printable>(project)` in [wrappers](wrappers.md#write-a-generic-step) proves `Printable` and nothing else. Write the condition in the call, as in `Audit<Writable>(project)`:

```csharp
// Audit.cs
namespace Projects;

public sealed class AuditLog
{
    public List<string> Entries { get; } = [];
}

[Step]
public readonly partial record struct Audit<TProof>([Requires(nameof(TProof))] Project Project)
{
    private void Execute(AuditLog log) => log.Entries.Add($"{typeof(TProof).Name} {Project.Id}");
}
```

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
public readonly partial record struct Archive([Requires<Writable>] Project Project)
{
    private void Execute(ProjectArchive archive) => archive.Projects.Add(Project);
}

[Step]
public sealed partial record ArchiveProject(int Id)
{
    private IStep<Project> Execute()
        => GetProjectById(Id).Do(project => CanWrite(project)).Do(project => Archive(project));
}

// ArchiveProject returns the project it checked, so its caller needs no second check.
[Step]
public sealed partial record ArchiveAndRename(int Id, string Name)
{
    private IStep<Project> Execute() => ArchiveProject(Id).Then(project => Rename(project, Name));
}
```

A leaf that produces a value with a condition can prove it on the return value:

```csharp
// CreateProject.cs
namespace Projects;

[Step]
public readonly partial record struct CreateProject(int Id, string Name)
{
    [return: Proves<Writable>]
    private Project Execute() => new(Id, Name, true);
}

[Step]
public sealed partial record CreateArchivedProject(int Id, string Name)
{
    private IStep<Project> Execute() => CreateProject(Id, Name).Do(project => Archive(project));
}
```

## Test the answer of a check that returns a bool

Write `When` on every `Proves` input of a leaf whose `bool` is the result of the check. Turn the answer into an error in one composition, and call that composition in the use cases. A check that needs no service can be a plain method, as `IsEditable` below, whose call is the answer:

```csharp
// CanEdit.cs
namespace Projects;

[Step]
public readonly partial record struct HasWriteAccess([Proves<Writable>(When = true)] Project Project)
{
    private bool Execute() => Project.IsWritable;
}

[Step]
public sealed partial record CanEdit([Ensures<Writable>] Project Project)
{
    private IStep<Unit> Execute()
        => HasWriteAccess(Project).Then(allowed => allowed ? Ok() : Error(new AccessDenied(Project.Id)));
}

public static class ProjectRules
{
    public static bool IsEditable([Proves<Writable>] this Project project) => project.IsWritable;
}

[Step]
public sealed partial record CanChange([Ensures<Writable>] Project Project)
{
    private IStep<Unit> Execute() => Project.IsEditable() ? Ok() : Error(new AccessDenied(Project.Id));
}
```

Test the answer in a conditional: `allowed`, `!allowed`, or `allowed && other`, whose true branch has the fact. For `When = false`, the false branch of `denied || other` has it. The true branch of `allowed || other` has no fact. `allowed & other`, `allowed == true`, a pattern, a `switch`, an operand that is not a `bool`, and an answer that `Map` computes, `OrElse` returns or another composition passes on prove nothing. A [wrapper](wrappers.md) that returns the value of its child, such as `Transaction(HasWriteAccess(project))`, keeps the proof. A call such as `project.IsEditable()` counts in the same places, and so does its name after `let`. The method must return exactly `bool`, not `Task<bool>`, and C# must call the method that has the attribute, not an interface method without it.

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
| Only one branch runs the check, or the check is inside the function `When`: `When(condition, CanWrite(project))` skips the check and succeeds when `condition` is false | No. Check on every branch that leads to the write. |
| The check ran in the body of `ForEach` | Only until the end of that iteration |
| The check ran in a branch of `WhenAll` or a step of `Validate` | Not in the others, also not in a later step of `Validate`. After the group succeeds, yes. |

Each step below loses the fact:

```csharp
// Wrong.cs
namespace Projects;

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
```

To write a changed value, give it a name and check that name:

```csharp
// RenameTwice.cs
namespace Projects;

[Step]
public sealed partial record RenameTwice(int Id, string First, string Second)
{
    private IStep<Project> Execute()
        => GetProjectById(Id).Do(project => CanWrite(project)).Then(project => Rename(project, First))
            .Do(renamed => CanWrite(renamed)).Then(renamed => Rename(renamed, Second));
}
```

## Fix what the build reports

- [FOAM401](../diagnostics/foam401.md): a path reaches the step without the check. Add the check on that path, with the name the step receives.
- [FOAM402](../diagnostics/foam402.md): a composition declares an `Ensures` that one of its paths does not prove. Run the check on that path.
- [FOAM403](../diagnostics/foam403.md): no step establishes the condition. Write a `Can<Verb>` composition with `[Ensures<...>]` that tests a `bool` method with `[Proves<...>]`.
- [FOAM404](../diagnostics/foam404.md): the check receives an expression. Name the value first, for example with `let`.
- [FOAM406](../diagnostics/foam406.md): the name in `nameof` is not a type parameter of the step. Name one that is. [FOAM407](../diagnostics/foam407.md): the call leaves the condition open. Write a concrete type, not your own type parameter.
- [FOAM408](../diagnostics/foam408.md): `When` on a leaf without a `bool` value, where you remove `When`, or `Proves` where no `bool` method answers, such as on a lambda or a method that returns `Task<bool>`. Write a `bool` method or a leaf. [FOAM409](../diagnostics/foam409.md): a `bool` leaf without it. Write `When = true` if the answer decides.

Foam checks the plan, not the data. If a value can change between the check and the write, let the write detect it and return an error such as `ProjectChanged`.
