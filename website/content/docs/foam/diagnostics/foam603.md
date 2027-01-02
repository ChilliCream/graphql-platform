---
title: "FOAM603"
metaTitle: "FOAM603: Message entry precondition - Foam"
description: "A Foam step exposed as a Mocha message must check its own inputs and result."
---

FOAM603 reports a Foam step exposed as a Mocha message that requires a check on its input or result, or an enclosing scope.

# What you saw

```text wrap
Message 'RenameProject' requires 'ProjectTracker.Writable' at entry. Mocha dispatch does not supply that proof for 'Project'. Put the precondition on an inner step. Establish it inside 'RenameProject.Execute'. Do not remove the safety check from the inner work. See https://chillicream.com/docs/foam/diagnostics/foam603 or docs/diagnostics/foam603.md in the Foam package.
```

# Why it fires

Mocha dispatch supplies the message inputs and hands the result back to the sender. It neither proves facts about the inputs nor checks the result. It also does not open a scope that the step declares. Declare these requirements on inner steps instead. Foam reports the input and result requirements of a message together.

# How to fix it

## A message input requires a fact

`RenameProject` assumes the supplied `Project` has already been checked for writes.

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record Project(string Title, bool IsWritable);
public sealed class Writable;

[Step]
public sealed partial record RenameProject([Requires<Writable>] Project Project, string Title)
    : Mocha.Mediator.ICommand<RenameProject.Result>
{
    private Foam.Result<Project> Execute() => Ok(Project with { Title = Title });
}
```

Move the requirement to the inner `Projects.Write.Rename` step. Run `Projects.CheckWrite` on the same project first. Use the generated response so Mocha can return `AccessDenied` if the check fails.

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record Project(string Title, bool IsWritable);
public sealed record AccessDenied;
public sealed class Writable;

public static partial class Projects
{
    [Step]
    public sealed partial record CheckWrite([Ensures<Writable>] Project Project)
    {
        private static bool IsWritable([Proves<Writable>] Project project) => project.IsWritable;

        private IStep<Unit> Execute() => IsWritable(Project) ? Ok() : Error(new AccessDenied());
    }
}

public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public sealed partial record Rename([Requires<Writable>] Project Project, string Title)
        {
            private Result<Project> Execute() => Ok(Project with { Title = Title });
        }
    }
}

[Step]
public sealed partial record RenameProject(Project Project, string Title)
    : Mocha.Mediator.ICommand<RenameProject.Result>
{
    private IStep<Project> Execute() => Projects.CheckWrite(Project).Then(_ => Projects.Write.Rename(Project, Title));
}
```

## The message record requires a scope

`[Requires<Operators.AuditRead>]` asks for the enclosing `Operators.AuditRead` wrapper. Mocha does not put the message inside that wrapper.

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record Project(string Title);

public sealed class AuditLog
{
    public int TitleReads { get; set; }
}

public static partial class Projects
{
    [Step]
    public sealed partial record RecordTitleRead
    {
        private Result<Unit> Execute(AuditLog log)
        {
            log.TitleReads++;
            return Ok();
        }
    }
}

public static partial class Operators
{
    [Step]
    public sealed partial record AuditRead(IStep<string> Next)
    {
        private IStep<string> Execute() => Projects.RecordTitleRead().Then(_ => Next);
    }
}

[Step, Requires<Operators.AuditRead>]
public sealed partial record ReadProjectTitle(Project Project) : Mocha.Mediator.IQuery<string>
{
    private IStep<string> Execute() => Ok(Project.Title);
}
```

Move `[Requires<Operators.AuditRead>]` to the inner read and call it inside `Operators.AuditRead` from the message's `Execute`. Register `AuditLog` in the application's services for this plan to run.

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record Project(string Title);

public sealed class AuditLog
{
    public int TitleReads { get; set; }
}

public static partial class Projects
{
    [Step]
    public sealed partial record RecordTitleRead
    {
        private Result<Unit> Execute(AuditLog log)
        {
            log.TitleReads++;
            return Ok();
        }
    }
}

public static partial class Operators
{
    [Step]
    public sealed partial record AuditRead(IStep<string> Next)
    {
        private IStep<string> Execute() => Projects.RecordTitleRead().Then(_ => Next);
    }
}

public static partial class Projects
{
    [Step, Requires<Operators.AuditRead>]
    public sealed partial record ReadTitle(Project Project)
    {
        private Result<string> Execute() => Ok(Project.Title);
    }
}

[Step]
public sealed partial record ReadProjectTitle(Project Project) : Mocha.Mediator.IQuery<string>
{
    private IStep<string> Execute() => Operators.AuditRead(Projects.ReadTitle(Project));
}
```

## The message result requires a fact

This query requires `Readable` on the project it returns, but Mocha returns the project without checking it:

```csharp
using Foam;

namespace ProjectTracker;

public sealed record Project(int Id, bool IsReadable);
public sealed class Readable;

public interface IProjectStore
{
    Project Get(int id);
}

[Step]
public sealed partial record ReadProject(int Id) : Mocha.Mediator.IQuery<Project>
{
    [return: Requires<Readable>]
    private Project Execute(IProjectStore store) => store.Get(Id);
}
```

```text wrap
Message 'ReadProject' requires 'ProjectTracker.Readable' on its result. Mocha gives the result to the sender without that check. Check it inside 'ReadProject.Execute'. See https://chillicream.com/docs/foam/diagnostics/foam603 or docs/diagnostics/foam603.md in the Foam package.
```

Put the requirement on the lookup. In the message's `Execute`, check the project returned by the lookup before returning it. Use the generated response so the query can return `AccessDenied` instead of a project when the check fails.

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record Project(int Id, bool IsReadable);
public sealed record AccessDenied;
public sealed class Readable;

public interface IProjectStore
{
    Project Get(int id);
}

public static partial class Projects
{
    [Step]
    public sealed partial record GetById(int Id)
    {
        [return: Requires<Readable>]
        private Project Execute(IProjectStore store) => store.Get(Id);
    }

    [Step]
    public sealed partial record CheckRead([Ensures<Readable>] Project Project)
    {
        private static bool CanRead([Proves<Readable>] Project project) => project.IsReadable;

        private IStep<Unit> Execute() => CanRead(Project) ? Ok() : Error(new AccessDenied());
    }
}

[Step]
public sealed partial record ReadProject(int Id) : Mocha.Mediator.IQuery<ReadProject.Result>
{
    private IStep<Project> Execute()
        => from project in Projects.GetById(Id)
           where Projects.CheckRead(project)
           select project;
}
```

# What not to do

Do not drop the requirement from the inner step to make the call compile. Without it, Foam no longer rejects other calls that skip the check or wrapper.

# Related

- [FOAM401: Missing input condition](./foam401.md): an inner call receives a value without the required fact.
- [FOAM501: Missing enclosing scope](./foam501.md) and [FOAM502: Missing scoped resource](./foam502.md): an inner call needs an enclosing scope or a scoped resource.
- [FOAM601: Incompatible message response](./foam601.md): the response cannot represent the step's result.
- [FOAM602: Multiple message interfaces](./foam602.md): a message step declares more than one Mocha contract.
- [FOAM101](./foam101.md), [FOAM104](./foam104.md), [FOAM107](./foam107.md), and [FOAM108](./foam108.md): other declaration errors.
- [Conditions](../conditions/index.md) and [Dispatch a step through Mocha](../hosting.md#mocha).
