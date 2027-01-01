# Conditions

Read [SKILL.md](SKILL.md) first. This page adds steps to its `ProjectTracker` project. For depth, see the [conditions guide](../conditions/index.md).

A **fact** is a condition that a check has proved for one value, named by an empty class such as `Writable`. Declare a fact when a later step relies on a check, such as permission to write. A model method that enforces its own rules needs no proof of them. Run guarded steps in a composition that establishes their conditions ([FOAM410](../diagnostics/foam410.md)).

For a [lookup](../best-practices.md#make-a-lookup-ask-for-its-check), put `[return: Requires<Authorized>]` on `Execute` if most callers check permission on that record. If a checked parent covers the record, take that parent as an input with `[Requires<Authorized>]` instead. Leave public data and context such as the signed-in user unmarked. `Authorized` is an application class. Prove it alongside each specific permission. Foam catches a missing check on a marked result ([FOAM411](../diagnostics/foam411.md)), not a wrong permission. Check every successful path or [pass the check to the caller](diagnostics.md) only for the record you return.

## Declare a fact

| Declaration                                                                                   | Meaning                                                                                                                                                            |
| --------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| `[Proves<Writable>] Project Project` on a leaf that returns no `bool`                         | When the leaf succeeds, the input is `Writable`. Foam trusts the leaf, so test it. This also applies to generic checks like `Projects.RequirePermission<TProof>`.  |
| `[Proves<Writable>(When = true)] Project Project` on an input of a leaf that returns a `bool` | The input is `Writable` only when the answer is `true`. Success alone proves nothing.                                                                              |
| `[Proves<Writable>] this Project project` on an input of a plain method that returns a `bool` | The input is `Writable` when the answer is `true`. A method has no `When`.                                                                                         |
| `[Ensures<Writable>] Project Project` on an input of a composition                            | When the composition succeeds, the input is `Writable`. The build verifies this.                                                                                   |
| `[Requires<Writable>] Project Project` on an input                                            | The caller must have proved `Writable` for this value.                                                                                                             |
| `[return: Proves<Tracked>]` on `Execute`                                                      | The value that this leaf returns is `Tracked`. A composition declares `[return: Ensures<Tracked>]`.                                                                |
| `[Proves(nameof(T))]`, `[Requires(nameof(T))]`                                                | The condition is the type argument for `T` in the call.                                                                                                            |
| `[Requires<TransactionScope>]` on a record or its group                                       | Every call of the step must be inside a `Provide` of a `TransactionScope`, directly or through a [wrapper](wrappers.md). [Resources](resources.md) has an example. |

Keep `Writable` public here so that `ProjectRules` can name it. For a private condition, use a `bool` method inside the group and call the check step from outside. For a check like `Projects.CanWrite`, put `Proves` on the input of a private `bool` method like `IsWritable`. Foam trusts its `true` answer and verifies the `Ensures` guarantee on every successful path through the composition. [Test](testing.md) both answers. Use a `bool` leaf if the check needs a service or waits for I/O. `Ensures` is optional except in recursive compositions. It reports a missing check in the composition rather than at each call that relies on it. See [FOAM405](../diagnostics/foam405.md) for misplaced attributes.

**To compare two values, check one record that holds both.** Create it once, as in `let count = new MemberCount(current, limit)`, and pass `count` to the check and the write. Test `count.Current < count.Limit` in a `bool` method with `[Proves<BelowLimit>] MemberCount count`. For `Amount > 30`, name the condition `LargeOrder` and keep the `30` in the method.

C# does not accept a type parameter in `[Requires<T>]`, so a generic step names it with `nameof`. In the same way, one generic check proves many conditions: `Projects.RequirePermission<Printable>(project)` in [wrappers](wrappers.md#write-a-generic-step) proves `Printable` and nothing else. Write the condition in the call, as in `Projects.Audit<Writable>(project)`:

```csharp
// Audit.cs
namespace ProjectTracker;
public sealed record AuditLog(List<string> Entries);
public static partial class Projects
{
    [Step]
    public readonly partial record struct Audit<TProof>([Requires(nameof(TProof))] Project Project)
    {
        private void Execute(AuditLog log) => log.Entries.Add($"{typeof(TProof).Name} {Project.Id}");
    }
}
```

## Put the check in the use case that writes

Load the value, check it, and use one name for it from the check to the write. `RenameProject` in SKILL.md does this with a query. This use case does it with methods:

```csharp
// ArchiveProject.cs
namespace ProjectTracker;
public sealed record ProjectArchive(List<Project> Projects);
public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public readonly partial record struct Archive([Requires<Writable>] Project Project)
        {
            private void Execute(ProjectArchive archive) => archive.Projects.Add(Project);
        }
    }
}
[Step]
public sealed partial record ArchiveProject(int Id)
{
    private IStep<Project> Execute()
        => Projects.GetById(Id)
            .Do(project => Projects.CanWrite(project))
            .Do(project => Projects.Write.Archive(project));
}

// ArchiveProject returns the project it checked, so its caller needs no second check.
[Step]
public sealed partial record ArchiveAndRename(int Id, string Name)
{
    private IStep<Project> Execute() => new ArchiveProject(Id).Then(project => Projects.Write.Rename(project, Name));
}
```

A leaf that produces a value with a condition can prove it on the return value:

```csharp
// CreateProject.cs
namespace ProjectTracker;
public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public readonly partial record struct Create(int Id, string Name)
        {
            [return: Proves<Writable>]
            private Project Execute() => new(Id, Name, true);
        }
    }
}
[Step]
public sealed partial record CreateArchivedProject(int Id, string Name)
{
    private IStep<Project> Execute() => Projects.Write.Create(Id, Name).Do(project => Projects.Write.Archive(project));
}
```

## Test the answer of a check that returns a bool

Write `When` on every `Proves` input of a leaf whose `bool` is the result of the check. A leaf like `HasWriteAccess` can return `Task<bool>` from `Execute`; only a plain method like `IsEditable` must return exactly `bool`. Turn the answer into an error in one composition, and call that composition in the use cases. A check that needs no service can be a plain method, as `IsEditable` below, whose call is the answer:

```csharp
// CanEdit.cs
namespace ProjectTracker;
public static class ProjectRules
{
    public static bool IsEditable([Proves<Writable>] this Project project) => project.IsWritable;
}
public static partial class Projects
{
    [Step]
    public readonly partial record struct HasWriteAccess([Proves<Writable>(When = true)] Project Project)
    {
        private bool Execute() => Project.IsWritable;
    }
    [Step]
    public sealed partial record CanEdit([Ensures<Writable>] Project Project)
    {
        private IStep<Unit> Execute()
            => Projects.HasWriteAccess(Project).Then(allowed => allowed ? Ok() : Error(new AccessDenied(Project.Id)));
    }
    [Step]
    public sealed partial record CanChange([Ensures<Writable>] Project Project)
    {
        private IStep<Unit> Execute() => Project.IsEditable() ? Ok() : Error(new AccessDenied(Project.Id));
    }
}
```

Test the answer in a conditional: `allowed`, `!allowed`, or `allowed && other`, whose true branch has the fact. For `When = false`, the false branch of `denied || other` has it. The true branch of `allowed || other` has no fact. `allowed & other`, `allowed == true`, a pattern, a `switch`, an operand that is not a `bool`, and an answer that `Map` computes, `OrElse` returns or another composition passes on prove nothing. A [wrapper](wrappers.md) that returns the value of its child, such as `Transaction(Projects.HasWriteAccess(project))`, keeps the proof. A call such as `project.IsEditable()` counts in the same places, and so does its name after `let`. The method must return exactly `bool`, not `Task<bool>`, and C# must call the method that has the attribute, not an interface method without it.

## Keep the fact on the way to the write

| What happens after the check                                                                                                                                                     | Is the fact still there?                                                                  |
| -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ----------------------------------------------------------------------------------------- |
| The same name is used in a later clause or lambda                                                                                                                                | Yes                                                                                       |
| A copy: `let copy = project`, a `var` pattern, or an upcast such as `(IProject)project`                                                                                          | Yes, on both names                                                                        |
| `Projects.CanWrite(project).MapError(...)`                                                                                                                                       | Yes, because an error still ends the plan                                                 |
| A composition returns the checked value                                                                                                                                          | Yes, for its caller                                                                       |
| A new value: `project with { ... }`, a second lookup, the result of a write                                                                                                      | No. Name the new value and check that name.                                               |
| The name is assigned, or passed by `ref` or `out`, anywhere in `Execute`                                                                                                         | No, not even after another check. Compute the new value under a new name.                 |
| An `OrElse` arm turns the failed check into `Ok()`                                                                                                                               | No. Let the error pass, or replace it with `MapError`.                                    |
| Only one branch runs the check, or the check is inside the function `When`: `When(condition, Projects.CanWrite(project))` skips the check and succeeds when `condition` is false | No. Check on every branch that leads to the write.                                        |
| The check ran in the body of `ForEach`                                                                                                                                           | Only until the end of that iteration                                                      |
| The check ran in a branch of `WhenAll` or a step of `Validate`                                                                                                                   | Not in the others, also not in a later step of `Validate`. After the group succeeds, yes. |

Each step below loses the fact:

```csharp
// Wrong.cs
namespace ProjectTracker;
// Wrong: FOAM401. The check covers `first`, and the write uses `second`.
[Step]
public sealed partial record RenameOther(int FirstId, int SecondId, string Name)
{
    private IStep<Project> Execute()
        => from first in Projects.GetById(FirstId)
           from second in Projects.GetById(SecondId)
           where Projects.CanWrite(first)
           select Projects.Write.Rename(second, Name);
}
// Wrong: FOAM401. The handler continues after a failed check.
[Step]
public sealed partial record RenameAnyway(int Id, string Name)
{
    private IStep<Project> Execute()
        => from project in Projects.GetById(Id)
           where Projects.CanWrite(project).OrElse(error => error switch { AccessDenied => Ok(), _ => error })
           select Projects.Write.Rename(project, Name);
}
```

To write a changed value, give it a name and check that name:

```csharp
// RenameTwice.cs
namespace ProjectTracker;
[Step]
public sealed partial record RenameTwice(int Id, string First, string Second)
{
    private IStep<Project> Execute()
        => Projects.GetById(Id).Do(project => Projects.CanWrite(project)).Then(project => Projects.Write.Rename(project, First))
            .Do(renamed => Projects.CanWrite(renamed)).Then(renamed => Projects.Write.Rename(renamed, Second));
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
