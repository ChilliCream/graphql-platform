---
title: "FOAM206"
metaTitle: "FOAM206: Unexpected operation binding - Foam"
description: "Unexpected operation binding: what this Foam build error means and how to fix it."
---

**Unexpected operation binding.** This is a build error.

# What you saw

```text wrap
'LoadTitle()' in 'global::Projects.Preview' binds to the wrong operation. C# selects 'Projects.Preview.LoadTitle()', not 'Projects.Titles.LoadTitle'. Qualify the intended target. See https://chillicream.com/docs/foam/diagnostics/foam206 or docs/diagnostics/foam206.md in the Foam package.
```

For a grouped step, use a lambda such as `.Then(id => Titles.LoadTitle(id))`. C# reads `.Then(Titles.LoadTitle)` as the nested record type and reports CS0119. If you import the factory with `using static Projects.TitlesExtensions;`, the short form `.Then(LoadTitle)` works unless another member hides it.

When Foam cannot verify the type arguments of an imported wrapper, it suggests explicit arguments if it can verify the resulting call. Otherwise, supply the type arguments yourself or compose the child step directly.

# Why it fires

A factory, composition operation, or outcome must bind to the operation Foam analyzed. If C# picks a different method or Foam cannot verify a generic factory's type arguments, Foam cannot guarantee that the code runs the work and produces the failures described by the plan.

Foam can report FOAM206 alongside a C# error when it cannot bind a grouped step during generation. This can happen when a method group names a nested step type or when two imported groups have the same name. Pass a lambda that calls the factory for the first case. Qualify the group with its namespace for the second, or use `extern alias` if two assemblies declare the same group in the same namespace. Foam reports the error even if code from another source generator makes the C# error go away. If only an import is missing or hidden, Foam reports [FOAM210](./foam210.md) next to the C# error.

# How to fix it

Compile each example separately.

## A member hides a factory

The member `Preview.LoadTitle` wins over the factory brought in by `using static`. An accessible member inherited from a base type can win the same way. When the member does not return the step record itself, for example `IStep<string> LoadTitle()`, a build reports [FOAM201](./foam201.md#a-member-of-the-composition-hides-a-step) instead.

```csharp
using Foam;
using static Projects.TitlesExtensions;

namespace Projects;

public static partial class Titles
{
    [Step]
    public sealed partial record LoadTitle
    {
        private Result<string> Execute() => Flow.Ok("Catalog");
    }
}

[Step]
public sealed partial record Preview
{
    private static Titles.LoadTitle LoadTitle() => new();
    private IStep<string> Execute() => LoadTitle();
}
```

Use the generated factory explicitly.

```csharp
using Foam;

namespace Projects;

public static partial class Titles
{
    [Step]
    public sealed partial record LoadTitle
    {
        private Result<string> Execute() => Flow.Ok("Catalog");
    }
}

[Step]
public sealed partial record Preview
{
    private static Titles.LoadTitle LoadTitle() => new();
    private IStep<string> Execute() => Titles.LoadTitle();
}
```

## Another static import wins

A helper overload from another static import can be a better C# match, even though only one Foam factory is visible.

```csharp
using Foam;
using static Projects.PreviewTitles;
using static Projects.TitlesExtensions;

namespace Projects;

public static partial class Titles
{
    [Step]
    public sealed partial record LoadTitle(object Id)
    {
        private Result<string> Execute() => Flow.Ok($"Project {Id}");
    }
}

public static class PreviewTitles
{
    public static Titles.LoadTitle LoadTitle(int id) => new("preview");
}

[Step]
public sealed partial record Preview(int Id)
{
    private IStep<string> Execute() => LoadTitle(Id);
}
```

Use `Titles.LoadTitle(Id)` to select the factory.

```csharp
using Foam;
using static Projects.PreviewTitles;

namespace Projects;

public static partial class Titles
{
    [Step]
    public sealed partial record LoadTitle(object Id)
    {
        private Result<string> Execute() => Flow.Ok($"Project {Id}");
    }
}

public static class PreviewTitles
{
    public static Titles.LoadTitle LoadTitle(int id) => new("preview");
}

[Step]
public sealed partial record Preview(int Id)
{
    private IStep<string> Execute() => Titles.LoadTitle(Id);
}
```

## A continuation names a helper instead of a factory

A method group, such as `LoadTitle` without parentheses, can bind to a helper in `Then` or `Do`.

```csharp
using Foam;
using static Projects.TitlesExtensions;

namespace Projects;

[Step]
public sealed partial record ReadId(int Id)
{
    private Result<int> Execute() => Flow.Ok(Id);
}

public static partial class Titles
{
    [Step]
    public sealed partial record LoadTitle(int Id)
    {
        private Result<string> Execute() => Flow.Ok($"Project {Id}");
    }
}

[Step]
public sealed partial record Preview(int Id)
{
    private static Titles.LoadTitle LoadTitle(int id) => new(0);
    private IStep<string> Execute() => new ReadId(Id).Then(LoadTitle);
}
```

Name the factory in the continuation. An explicit lambda makes it clear which value it receives.

```csharp
using Foam;
using static Projects.TitlesExtensions;

namespace Projects;

[Step]
public sealed partial record ReadId(int Id)
{
    private Result<int> Execute() => Flow.Ok(Id);
}

public static partial class Titles
{
    [Step]
    public sealed partial record LoadTitle(int Id)
    {
        private Result<string> Execute() => Flow.Ok($"Project {Id}");
    }
}

[Step]
public sealed partial record Preview(int Id)
{
    private static Titles.LoadTitle LoadTitle(int id) => new(0);
    private IStep<string> Execute() => new ReadId(Id).Then(id => Titles.LoadTitle(id));
}
```

## An instance method wins over a wrapper

C# chooses the instance method `LoadTitle.PreviewOnly` before considering the generated wrapper extension. An authored extension can also win a call meant for a Foam extension.

```csharp
using Foam;

namespace Projects;

[Step]
public sealed partial record LoadTitle
{
    private Result<string> Execute() => Flow.Ok("Catalog");
    public Operators.PreviewOnly PreviewOnly() => new(Flow.Ok("Placeholder"));
}

public static partial class Operators
{
    [Step]
    public sealed partial record PreviewOnly(IStep<string> Next)
    {
        private IStep<string> Execute() => Next;
    }
}

[Step]
public sealed partial record Preview
{
    private IStep<string> Execute() => new LoadTitle().PreviewOnly();
}
```

Call `Operators.PreviewOnly` and pass the child explicitly.

```csharp
using Foam;

namespace Projects;

[Step]
public sealed partial record LoadTitle
{
    private Result<string> Execute() => Flow.Ok("Catalog");
    public Operators.PreviewOnly PreviewOnly() => new(Flow.Ok("Placeholder"));
}

public static partial class Operators
{
    [Step]
    public sealed partial record PreviewOnly(IStep<string> Next)
    {
        private IStep<string> Execute() => Next;
    }
}

[Step]
public sealed partial record Preview
{
    private IStep<string> Execute() => Operators.PreviewOnly(new LoadTitle());
}
```

A method that merely looks like a wrapper is not a declared plan call. It can also report FOAM201 if the generator cannot lift it. Replace it with a declared wrapper or a built-in operation that expresses the intended work.

## A method hides a fluent combinator

Here `Map` binds to the record's instance method, which ignores the projection. An extension in scope can also win over Foam's extension.

```csharp
using System;
using Foam;

namespace Projects;

[Step]
public sealed partial record LoadTitle
{
    private Result<string> Execute() => Flow.Ok("Catalog");
    public IStep<int> Map(Func<string, int> map) => Flow.Ok(0);
}

[Step]
public sealed partial record Preview
{
    private IStep<int> Execute() => new LoadTitle().Map(title => title.Length);
}
```

Rename the competing method so that the fluent call selects Foam's `Map`. If you cannot rename an instance method, use the source as `IStep<T>` so that the instance method is not a candidate.

```csharp
using System;
using Foam;

namespace Projects;

[Step]
public sealed partial record LoadTitle
{
    private Result<string> Execute() => Flow.Ok("Catalog");
    public IStep<int> Map(Func<string, int> map) => Flow.Ok(0);
}

[Step]
public sealed partial record Preview
{
    private IStep<int> Execute() => ((IStep<string>)new LoadTitle()).Map(title => title.Length);
}
```

## A query clause binds to a non-Foam method

C# translates query clauses into method calls. Here `where` calls the record's `Where`, which never applies the check. The same issue can affect the methods behind `select`, `let`, a second `from`, or a typed `from`.

```csharp
using System;
using Foam;

namespace Projects;

[Step]
public sealed partial record LoadTitle
{
    private Result<string> Execute() => Flow.Ok("Catalog");
    public IStep<string> Where(Func<string, IStep<Unit>> check) => this;
}

[Step]
public sealed partial record Preview
{
    private IStep<string> Execute() => from title in new LoadTitle() where Flow.Ok() select title;
}
```

Remove or rename the competing method to keep the query, or write the check with Foam's fluent `Do` operation. `Do` runs the check and keeps the title as the success value.

```csharp
using System;
using Foam;

namespace Projects;

[Step]
public sealed partial record LoadTitle
{
    private Result<string> Execute() => Flow.Ok("Catalog");
    public IStep<string> Where(Func<string, IStep<Unit>> check) => this;
}

[Step]
public sealed partial record Preview
{
    private IStep<string> Execute() => new LoadTitle().Do(_ => Flow.Ok());
}
```

## A helper hides a Foam outcome

In a leaf, an unqualified `Ok` or `Error` can select an authored method instead of the outcome Foam expects.

```csharp
using Foam;

namespace Projects;

[Step]
public sealed partial record ReadTitle(string Title)
{
    private static Result<string> Ok(string value) => Flow.Ok($"Preview: {value}");
    private Result<string> Execute() => Ok(Title);
}
```

Qualify the outcome with `Flow`. Compute any intended change to the value before passing it to `Flow.Ok`.

```csharp
using Foam;

namespace Projects;

[Step]
public sealed partial record ReadTitle(string Title)
{
    private Result<string> Execute() => Flow.Ok($"Preview: {Title}");
}
```

## Foam cannot infer the factory's type arguments

C# can infer an anonymous type for `TTag`, but Foam cannot name that type in generated code. This case reports [FOAM222](./foam222.md).

```csharp
using Foam;

namespace Projects;

public static partial class Operators
{
    [Step]
    public sealed partial record Tagged<TValue, TTag>(IStep<TValue> Next, TTag Tag)
    {
        private IStep<TValue> Execute() => Next;
    }
}

[Step]
public sealed partial record Preview
{
    private IStep<string> Execute() => Operators.Tagged(Flow.Ok("Catalog"), new { Source = "Preview" });
}
```

Qualify the factory and supply nameable type arguments. Here the wrapper treats the tag as data, so `object` is sufficient. Use a named record instead if the wrapper needs the tag's members.

```csharp
using Foam;

namespace Projects;

public static partial class Operators
{
    [Step]
    public sealed partial record Tagged<TValue, TTag>(IStep<TValue> Next, TTag Tag)
    {
        private IStep<TValue> Execute() => Next;
    }
}

[Step]
public sealed partial record Preview
{
    private IStep<string> Execute() => Operators.Tagged<string, object>(Flow.Ok("Catalog"), new { Source = "Preview" });
}
```

## An extension method hides the type of an argument

The value of a step has no C# type until its factory is generated. If an extension method has the same name as a method of that value, C# picks the extension until then, so the type of the call is only a guess. Foam corrects the guess in most places. A generic step call without written type arguments is different, because the plan is built with the type arguments of the guess. Foam reports FOAM206 when the real type of the argument gives the call other type arguments.

Here `Box.Total` returns `int` and the extension method `Total` returns `double`:

```csharp
using Foam;

namespace Projects;

public sealed record Box(int Size)
{
    public int Total() => Size;
}

public static class BoxExtensions
{
    public static double Total(this Box box) => box.Size * 1.5;
}

public static partial class Boxes
{
    [Step]
    public sealed partial record GetBox(int Id)
    {
        private Box Execute() => new(Id);
    }
}

public static partial class Values
{
    [Step]
    public sealed partial record Keep<T>(T Value)
    {
        private T Execute() => Value;
    }
}

[Step]
public sealed partial record Preview(int Id)
{
    private IStep<int> Execute() => Boxes.GetBox(Id).Then(box => Values.Keep(box.Total()));
}
```

```text wrap
Foam cannot infer the type arguments for 'Values.Keep(box.Total())' in 'Projects.Preview'. Specify the type arguments explicitly: 'Values.Keep<T>(box.Total())'. Replace the type parameter names with actual types. See https://chillicream.com/docs/foam/diagnostics/foam206 or docs/diagnostics/foam206.md in the Foam package.
```

Write the type argument. Use the type that the method of the value returns, here `int`.

```csharp
using Foam;

namespace Projects;

public sealed record Box(int Size)
{
    public int Total() => Size;
}

public static class BoxExtensions
{
    public static double Total(this Box box) => box.Size * 1.5;
}

public static partial class Boxes
{
    [Step]
    public sealed partial record GetBox(int Id)
    {
        private Box Execute() => new(Id);
    }
}

public static partial class Values
{
    [Step]
    public sealed partial record Keep<T>(T Value)
    {
        private T Execute() => Value;
    }
}

[Step]
public sealed partial record Preview(int Id)
{
    private IStep<int> Execute() => Boxes.GetBox(Id).Then(box => Values.Keep<int>(box.Total()));
}
```

A call whose type arguments stay the same needs no change. With a step `Larger<T>(T Left, T Right)`, the call `Larger(box.Total(), 2.0)` uses `double` with either type of `box.Total()`. Tuple types with different element names count as different type arguments.

## Another source generator declares an argument

Source generators do not see each other's code. If an argument comes from another generator, Foam does not know its type. When several imported steps share the name of the call, Foam then has to guess which one you mean, and C# can pick a different one later.

Here another generator adds this class to your project:

```csharp
namespace Tracker;

public static class Drafts
{
    public static Project Current { get; } = new(1, true);
}
```

Foam cannot see that `Drafts.Current` is a `Project`:

```csharp
using Foam;
using static Tracker.InitiativesExtensions;
using static Tracker.ProjectsExtensions;

namespace Tracker
{
    public sealed record Project(int Id, bool Writable);
    public sealed record ProjectLocked(int Id);

    public static partial class Projects
    {
        [Step]
        public sealed partial record CanWrite(Project Project)
        {
            private Result<Unit> Execute()
                => Project.Writable ? Flow.Ok() : Flow.Error(new ProjectLocked(Project.Id));
        }
    }
}

namespace Tracker
{
    public sealed record Initiative(int Id, bool Writable);
    public sealed record InitiativeLocked(int Id);

    public static partial class Initiatives
    {
        [Step]
        public sealed partial record CanWrite(Initiative Initiative)
        {
            private Result<Unit> Execute()
                => Initiative.Writable ? Flow.Ok() : Flow.Error(new InitiativeLocked(Initiative.Id));
        }
    }
}

namespace Planning
{
    [Step]
    public sealed partial record CheckDraft
    {
        private IStep<Unit> Execute() => CanWrite(Tracker.Drafts.Current);
    }
}
```

```text wrap
'CanWrite(Tracker.Drafts.Current)' in 'global::Planning.CheckDraft' binds to the wrong operation. C# selects 'Tracker.ProjectsExtensions.CanWrite(Tracker.Project)', not 'Tracker.Initiatives.CanWrite'. Foam cannot see the type of 'Tracker.Drafts.Current' while it generates code. Cast the argument to its type. See https://chillicream.com/docs/foam/diagnostics/foam206 or docs/diagnostics/foam206.md in the Foam package.
```

Cast the argument to its type. Foam can read the type from the cast.

```csharp
using Foam;
using static Tracker.InitiativesExtensions;
using static Tracker.ProjectsExtensions;

namespace Tracker
{
    public sealed record Project(int Id, bool Writable);
    public sealed record ProjectLocked(int Id);

    public static partial class Projects
    {
        [Step]
        public sealed partial record CanWrite(Project Project)
        {
            private Result<Unit> Execute()
                => Project.Writable ? Flow.Ok() : Flow.Error(new ProjectLocked(Project.Id));
        }
    }
}

namespace Tracker
{
    public sealed record Initiative(int Id, bool Writable);
    public sealed record InitiativeLocked(int Id);

    public static partial class Initiatives
    {
        [Step]
        public sealed partial record CanWrite(Initiative Initiative)
        {
            private Result<Unit> Execute()
                => Initiative.Writable ? Flow.Ok() : Flow.Error(new InitiativeLocked(Initiative.Id));
        }
    }
}

namespace Planning
{
    [Step]
    public sealed partial record CheckDraft
    {
        private IStep<Unit> Execute() => CanWrite((Tracker.Project)Tracker.Drafts.Current);
    }
}
```

## Another source generator declares a type argument

A written type argument can also come from another generator. When the step returns a value of that type, Foam cannot build the plan, because it does not know the type.

Here another generator adds this class to your project:

```csharp
namespace Projects;

public sealed partial class Summary
{
    public override string ToString() => "Launch: 3 tasks";
}
```

Foam cannot see the type `Summary`:

```csharp
using Foam;

namespace Projects;

public static partial class Values
{
    [Step]
    public sealed partial record Keep<T>(T Value)
    {
        private T Execute() => Value;
    }
}

public static partial class Values
{
    [Step]
    public sealed partial record Show(object Value)
    {
        private string Execute() => $"{Value}";
    }
}

[Step]
public sealed partial record ShowSummary
{
    private IStep<string> Execute() => Values.Keep<Summary>(new Summary()).Then(summary => Values.Show(summary));
}
```

```text wrap
Foam does not know the type argument 'Summary' of 'Values.Keep<Summary>(new Summary())' in 'Projects.ShowSummary'. Another source generator can declare it, but source generators do not see each other's code. Declare 'Summary' in your own code, or write a type argument that Foam knows, such as 'object'. See https://chillicream.com/docs/foam/diagnostics/foam206 or docs/diagnostics/foam206.md in the Foam package.
```

The generated class is `partial`, so you can declare the type yourself and leave its members to the generator.

```csharp
using Foam;

namespace Projects;

public sealed partial class Summary;

public static partial class Values
{
    [Step]
    public sealed partial record Keep<T>(T Value)
    {
        private T Execute() => Value;
    }
}

public static partial class Values
{
    [Step]
    public sealed partial record Show(object Value)
    {
        private string Execute() => $"{Value}";
    }
}

[Step]
public sealed partial record ShowSummary
{
    private IStep<string> Execute() => Values.Keep<Summary>(new Summary()).Then(summary => Values.Show(summary));
}
```

If the class is not `partial`, use a type that Foam knows. `Show` takes an `object`, so `Keep<object>(new Summary())` works here as well.

Foam reports FOAM206 only when the step belongs to the same project. If `Keep` comes from a referenced project, the call is reported as [FOAM201](./foam201.md) instead. Both fixes work there too.

## Generated code changes which check a condition calls

A method with [`Proves` on an input](../conditions/index.md#check-with-a-method) proves a condition when it returns `true`. Foam reads which method the call selects before any generated code exists. That code can come from another source generator or from Foam itself. If it adds an overload that fits better, or a type that an overload takes, C# calls that method instead. When its answer does not prove the same condition on the same value, Foam reports FOAM206, because the guarded step would run without the check.

Here another generator adds this method to your project:

```csharp
namespace ProjectTracker;

public static partial class ProjectRules
{
    public static bool IsOwnedBy(this Project project, int user) => true;
}
```

`RenameProject` relies on the method with `Proves`, which takes an `object`:

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record Project(int Id, int OwnerId);
public sealed record AccessDenied(int Id);
public sealed class Writable;

public static partial class ProjectRules
{
    public static bool IsOwnedBy([Proves<Writable>] this Project project, object user)
        => project.OwnerId.Equals(user);
}

public static partial class Projects
{
    [Step]
    public readonly partial record struct GetById(int Id)
    {
        private Project Execute() => new(Id, 1);
    }
}

public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public readonly partial record struct Rename([Requires<Writable>] Project Project, string Name)
        {
            private string Execute() => $"{Project.Id}: {Name}";
        }
    }
}

[Step]
public sealed partial record RenameProject(int Id, int User, string Name)
{
    private IStep<string> Execute()
        => from project in Projects.GetById(Id)
           where project.IsOwnedBy(User) ? Ok() : Error(new AccessDenied(project.Id))
           from renamed in Projects.Write.Rename(project, Name)
           select renamed;
}
```

```text wrap
'project.IsOwnedBy(User)' in 'global::ProjectTracker.RenameProject' binds to the wrong operation. C# selects 'ProjectTracker.ProjectRules.IsOwnedBy(ProjectTracker.Project, int)', whose answer does not prove 'Writable' on 'project'. Before the generated code existed, C# selected another method. Cast the arguments to the input types of the method that declares 'Proves', or call it through its class. See https://chillicream.com/docs/foam/diagnostics/foam206 or docs/diagnostics/foam206.md in the Foam package.
```

Cast the argument to the type of the input. C# then selects your method again. A cast does not help when the generated method has the same inputs and its class is in a nearer namespace. In that case, call your method through its class, as in `ProjectRules.IsOwnedBy(project, User)`. If you can, give your method a name that the other generator does not use.

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record Project(int Id, int OwnerId);
public sealed record AccessDenied(int Id);
public sealed class Writable;

public static partial class ProjectRules
{
    public static bool IsOwnedBy([Proves<Writable>] this Project project, object user)
        => project.OwnerId.Equals(user);
}

public static partial class Projects
{
    [Step]
    public readonly partial record struct GetById(int Id)
    {
        private Project Execute() => new(Id, 1);
    }
}

public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public readonly partial record struct Rename([Requires<Writable>] Project Project, string Name)
        {
            private string Execute() => $"{Project.Id}: {Name}";
        }
    }
}

[Step]
public sealed partial record RenameProject(int Id, int User, string Name)
{
    private IStep<string> Execute()
        => from project in Projects.GetById(Id)
           where project.IsOwnedBy((object)User) ? Ok() : Error(new AccessDenied(project.Id))
           from renamed in Projects.Write.Rename(project, Name)
           select renamed;
}
```

## Generated code changes the type of an operand

The answer of a leaf or a method proves a condition only when it decides which branch runs. In `allowed && other`, it does when both operands are a `bool`. A type can also declare operators that C# uses for `&&` and `||`, and these can have any result. If generated code changes an operand to such a type after Foam has read the condition, the guarded step could run although the check failed. Foam then reports FOAM206, also when the operators of that type work like those of `bool`, because it does not look into them.

Here another generator adds an overload that returns a type of its own:

```csharp
namespace ProjectTracker;

public static partial class Features
{
    public static Feature IsEnabled(string name) => new(name == "rename");
}

public sealed record Feature(bool Value)
{
    public static implicit operator Feature(bool value) => new(value);
    public static Feature operator &(Feature left, Feature right) => new(left.Value & right.Value);
    public static bool operator true(Feature feature) => feature.Value;
    public static bool operator false(Feature feature) => !feature.Value;
    public static implicit operator bool(Feature feature) => feature.Value;
}
```

`RenameProject` tests the answer of `HasWriteAccess` next to the result of that method:

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record Project(int Id, bool IsWritable);
public sealed record AccessDenied(int Id);
public sealed class Writable;

public static partial class Features
{
    public static bool IsEnabled(object name) => name is "rename";
}

public static partial class Projects
{
    [Step]
    public readonly partial record struct GetById(int Id)
    {
        private Project Execute() => new(Id, true);
    }
}

public static partial class Projects
{
    [Step]
    public readonly partial record struct HasWriteAccess([Proves<Writable>(When = true)] Project Project)
    {
        private bool Execute() => Project.IsWritable;
    }
}

public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public readonly partial record struct Rename([Requires<Writable>] Project Project, string Name)
        {
            private string Execute() => $"{Project.Id}: {Name}";
        }
    }
}

[Step]
public sealed partial record RenameProject(int Id, string Name)
{
    private IStep<string> Execute()
        => from project in Projects.GetById(Id)
           from allowed in Projects.HasWriteAccess(project)
           where allowed && Features.IsEnabled("rename") ? Ok() : Error(new AccessDenied(project.Id))
           from renamed in Projects.Write.Rename(project, Name)
           select renamed;
}
```

```text wrap
'allowed && Features.IsEnabled("rename")' in 'global::ProjectTracker.RenameProject' binds to the wrong operation. C# selects the '&&' of 'ProjectTracker.Feature', but Foam read it as the one of 'bool' before the generated code existed. The condition can therefore ignore the answer of 'allowed'. Cast the operands to 'bool'. See https://chillicream.com/docs/foam/diagnostics/foam206 or docs/diagnostics/foam206.md in the Foam package.
```

Cast the operand to `bool`. C# then uses the `&&` of `bool`, and the answer decides again.

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record Project(int Id, bool IsWritable);
public sealed record AccessDenied(int Id);
public sealed class Writable;

public static partial class Features
{
    public static bool IsEnabled(object name) => name is "rename";
}

public static partial class Projects
{
    [Step]
    public readonly partial record struct GetById(int Id)
    {
        private Project Execute() => new(Id, true);
    }
}

public static partial class Projects
{
    [Step]
    public readonly partial record struct HasWriteAccess([Proves<Writable>(When = true)] Project Project)
    {
        private bool Execute() => Project.IsWritable;
    }
}

public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public readonly partial record struct Rename([Requires<Writable>] Project Project, string Name)
        {
            private string Execute() => $"{Project.Id}: {Name}";
        }
    }
}

[Step]
public sealed partial record RenameProject(int Id, string Name)
{
    private IStep<string> Execute()
        => from project in Projects.GetById(Id)
           from allowed in Projects.HasWriteAccess(project)
           where allowed && (bool)Features.IsEnabled("rename") ? Ok() : Error(new AccessDenied(project.Id))
           from renamed in Projects.Write.Rename(project, Name)
           select renamed;
}
```

A type can have the operators and no conversion to `bool`. The cast then does not compile, and the message says so. Write `(Features.IsEnabled("rename") ? true : false)` instead.

Foam also reports FOAM206 for a condition that tests no such answer when the generated plan cannot test the new type of the condition. That is a type without a conversion to `bool`, or `dynamic` when the plan repeats the condition for a branch. The message then says `The condition has the type 'dynamic', but Foam read it as 'bool' before the generated code existed.` The fix is the same.

## Generated code changes the type of a value

A composition must compute each value in the type that Foam read. This applies to the results of `let`, `select`, `Map` and `Ok`, the items of a loop, a resource, the arguments of a step before its child, and the variables that a condition passes to a branch. Foam reads these types before any generated code exists and writes them into the plan. If C# gives a value another type in the finished build, Foam reports FOAM206. It also does so when the new type converts to the old one, because later code can select another overload for it or print something else.

The generated code can come from Foam itself. The part of a step that Foam generates implements the interface `IStep<T>`. For a step that can fail, Foam also generates a type named `Error`, which holds the errors of the step. C# cannot select a method that takes one of these types until that code exists.

In this example, `GetProjectName` can fail with `ProjectNotFound`. Foam generates `GetProjectName.Error` for it, and a `ProjectNotFound` converts to that type:

```csharp
using Foam;
using static Foam.Flow;

namespace Projects;

public sealed record ProjectNotFound(int Id);

[Step]
public sealed partial record GetProjectName(int Id)
{
    private Result<string> Execute() => Id == 1 ? Ok("Foam") : Error(new ProjectNotFound(Id));
}

public static class Report
{
    public static object Create(object value) => value;
    public static string Create(GetProjectName.Error error) => "The project was not found.";
}

[Step]
public sealed partial record ShowReport(int Id)
{
    private IStep<string> Execute()
        => Ok(Report.Create(new ProjectNotFound(Id))).Map(report => $"Report: {report}");
}
```

When Foam reads `ShowReport`, `GetProjectName.Error` does not exist yet. Only the first `Create` fits, and it returns an `object`. In the finished build, C# selects the second one, which returns a `string`:

```text wrap
'Report.Create(new ProjectNotFound(Id))' in 'global::Projects.ShowReport' binds to the wrong operation. The value has the type 'string', but Foam read it as 'object' before the generated code existed. Cast the value to 'string', or to 'object' to keep the type that Foam read. See https://chillicream.com/docs/foam/diagnostics/foam206 or docs/diagnostics/foam206.md in the Foam package.
```

Cast the value to the type that C# gives it. Foam then reads the same type:

```csharp
using Foam;
using static Foam.Flow;

namespace Projects;

public sealed record ProjectNotFound(int Id);

[Step]
public sealed partial record GetProjectName(int Id)
{
    private Result<string> Execute() => Id == 1 ? Ok("Foam") : Error(new ProjectNotFound(Id));
}

public static class Report
{
    public static object Create(object value) => value;
    public static string Create(GetProjectName.Error error) => "The project was not found.";
}

[Step]
public sealed partial record ShowReport(int Id)
{
    private IStep<string> Execute()
        => Ok((string)Report.Create(new ProjectNotFound(Id))).Map(report => $"Report: {report}");
}
```

The cast does not change which method runs. It only states the type of the result.

Another source generator can cause the same error, for example when it adds an overload that returns a `long` instead of an `int`. The fix is the same. If that generator also declares the new type, Foam cannot see it, so cast the value to a type from your own code or a library. Foam cannot pass on a `dynamic` value either, so the message then names only the type that Foam read.

For a variable in a condition, cast the value that it reads, as in `(long)GetSize(Id) is var size`, or declare the variable with its type, as in `GetSize(Id) is long size`.

## Generated code makes a variable a ref struct

A branch cannot read a variable of a ref struct type from the condition, because Foam stores its value in the plan until the branch runs. For a type that Foam knows, this is [FOAM201](./foam201.md#a-branch-reads-a-span-from-the-condition). While Foam writes the plan, it cannot see a ref struct that another generator declares. It also cannot see that C# will select an overload that returns a ref struct, when that overload takes a generated type such as the `Error` type of a step. In both cases, the build reports FOAM206 at the variable, next to C# errors in the generated file.

Here another generator adds this type to your project:

```csharp
namespace Projects;

public readonly ref struct ProjectKey(string text)
{
    public bool IsValid => text.StartsWith("P-");
    public string Number => text.Substring(2);
}
```

The first branch reads `key`:

```csharp
using Foam;

namespace Projects;

[Step]
public sealed partial record FindProject(string Number)
{
    private string Execute() => "Project " + Number;
}

[Step]
public sealed partial record Find(string Text)
{
    private IStep<string> Execute()
        => new ProjectKey(Text) is ProjectKey { IsValid: true } key ? new FindProject(key.Number) : new FindProject("0");
}
```

```text wrap
'global::Projects.Find' cannot compose the branch that reads 'key'. 'key' has the type 'Projects.ProjectKey'. Foam did not see this ref struct before the generated code existed, and a branch cannot take one. Compute what the branch needs with 'Map' first, and cast the result to its type. See https://chillicream.com/docs/foam/diagnostics/foam206 or docs/diagnostics/foam206.md in the Foam package.
```

Read the value in `Map`, where the variable does not leave the expression. Foam does not know the type of `key.Number`, so the cast states it.

```csharp
using Foam;
using static Foam.Flow;

namespace Projects;

[Step]
public sealed partial record FindProject(string Number)
{
    private string Execute() => "Project " + Number;
}

[Step]
public sealed partial record Find(string Text)
{
    private IStep<string> Execute()
        => Ok(Text)
            .Map(text => (string)(new ProjectKey(text) is ProjectKey { IsValid: true } key ? key.Number : "0"))
            .Then(number => new FindProject(number));
}
```

## A factory overload or its inferred types change after generation

Even a qualified call can bind differently once generated interfaces are present. For example, a record may become an `IStep<int>`, making an authored overload in a referenced assembly a better match than the generated factory taking `object`. Use argument types that match the intended factory's declared inputs. If the factory itself is correct but its inferred type arguments changed, specify the intended type arguments explicitly. This example needs a separate assembly that declares the factory and competing overload.

## A composition calls `Assume`

`Assume<TCondition>()` works only in a test, outside a composition. Remove the call from `Execute` and establish the condition in the plan before calling the guarded step. See [FOAM410](./foam410.md) for how to run that step on its own in a test.

# What not to do

Do not assume that changing a helper's return type to the intended step record fixes the call. The first example already returns that record, but C# still selects the helper, which can change the inputs or construct different work.

# Related

- [FOAM201: Unrecognized plan construct](./foam201.md): the generator cannot turn an expression into a plan node.
- [FOAM202: Ambiguous step call](./foam202.md): more than one Foam factory matches.
- [FOAM210: Unknown step](./foam210.md): no visible Foam factory matches, or its import is missing or hidden.
- [FOAM216: Non-positional step constructor call](./foam216.md): C# selects a constructor other than the positional one.
- [FOAM302: Unknown error type](./foam302.md): an error type does not match the one Foam inferred.
- [Compose steps](../composition/index.md): use Foam factories and combinators to build the plan.
