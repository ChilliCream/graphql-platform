---
title: "FOAM601"
metaTitle: "FOAM601: Incompatible message response - Foam"
description: "Incompatible message response: what this Foam build error means and how to fix it."
---

**Incompatible message response.** This is a build error.

# What you saw

```text wrap
Message 'GetProjectTitle' cannot expose response 'string'. Execute produces 'global::System.String' and can fail with 'global::ProjectTracker.ProjectNotFound'. Use the generated result as the response: 'IQuery<GetProjectTitle.Result>'. Do not discard declared failures to keep a response-free command. See https://chillicream.com/docs/foam/diagnostics/foam601 or docs/diagnostics/foam601.md in the Foam package.
```

# Why it fires

A Mocha response must represent every declared step outcome: the success value and any typed failures. A plain `IQuery<T>` or `ICommand<T>` works only when `T` exactly matches the success type, including nullability, and no declared failures can escape. An `ICommand` without a response works only for `Unit` with no declared failures.

If a handwritten step without a contract or another open call lets unknown errors escape, Foam rejects the message and does not generate its handler. Changing the response type alone cannot fix this. The unknown-error variant says `Foam cannot determine every error type that Execute can return.` Its guide names the call: `Handle every error of '{call}' with OrElse or MapError, or call a step with known errors.` If the only cause is an `object`-typed mapper arm, the guide is `Return concrete error types from MapError arms.` The call guide takes precedence when both causes escape. `_ => error` satisfies [FOAM310](./foam310.md) but still allows an unknown error to escape; to close the set, handle remaining failures with a step with known errors or map them to a concrete error.

If an invalid callee is the only cause, Foam reports that callee's original diagnostic (for example, FOAM101 on its declaration), not an additional FOAM601. A response-free `ICommand` whose composition also has the wrong success type reports `can fail with 'unknown'` in the incompatible-response diagnostic when the error set is not yet known.

# How to fix it

Compile each example separately in a project that references `Foam` and `Mocha.Mediator`. Use the message record's own generated `Result` as the response. Keep a query as a query and a command as a command.

## A query response leaves out a declared failure

`string` can carry the title but not `ProjectNotFound`.

```csharp
using System.Collections.Generic;
using Foam;
using Mocha.Mediator;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record ProjectNotFound(int Id);

[Step]
public sealed partial record GetProjectTitle(int Id) : IQuery<string>
{
    private Result<string> Execute(IReadOnlyDictionary<int, string> titles)
        => titles.TryGetValue(Id, out var title) ? Ok(title) : Error(new ProjectNotFound(Id));
}
```

Use `IQuery<GetProjectTitle.Result>` so the caller can distinguish the two outcomes.

```csharp
using System.Collections.Generic;
using Foam;
using Mocha.Mediator;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record ProjectNotFound(int Id);

[Step]
public sealed partial record GetProjectTitle(int Id) : IQuery<GetProjectTitle.Result>
{
    private Result<string> Execute(IReadOnlyDictionary<int, string> titles)
        => titles.TryGetValue(Id, out var title) ? Ok(title) : Error(new ProjectNotFound(Id));
}
```

## A command response leaves out a failure from a called step

`Map` changes the success value, but `AlreadyArchived` still reaches the command.

```csharp
using System.Collections.Generic;
using Foam;
using Mocha.Mediator;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record AlreadyArchived(int Id);

public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public sealed partial record Archive(int Id)
        {
            private Result<Foam.Unit> Execute(HashSet<int> archived) => archived.Add(Id) ? Ok() : Error(new AlreadyArchived(Id));
        }
    }
}

[Step]
public sealed partial record ArchiveProject(int Id) : ICommand<int>
{
    private IStep<int> Execute() => Projects.Write.Archive(Id).Map(_ => Id);
}
```

Use `ICommand<ArchiveProject.Result>` to return the ID or the declared failure.

```csharp
using System.Collections.Generic;
using Foam;
using Mocha.Mediator;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record AlreadyArchived(int Id);

public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public sealed partial record Archive(int Id)
        {
            private Result<Foam.Unit> Execute(HashSet<int> archived) => archived.Add(Id) ? Ok() : Error(new AlreadyArchived(Id));
        }
    }
}

[Step]
public sealed partial record ArchiveProject(int Id) : ICommand<ArchiveProject.Result>
{
    private IStep<int> Execute() => Projects.Write.Archive(Id).Map(_ => Id);
}
```

## A command without a response can fail

`Unit` carries no success data, but the caller still needs to know whether the archive succeeded.

```csharp
using System.Collections.Generic;
using Foam;
using Mocha.Mediator;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record AlreadyArchived(int Id);

[Step]
public sealed partial record ArchiveProject(int Id) : ICommand
{
    private Result<Foam.Unit> Execute(HashSet<int> archived) => archived.Add(Id) ? Ok() : Error(new AlreadyArchived(Id));
}
```

Use `ICommand<ArchiveProject.Result>` even though there is no success data.

```csharp
using System.Collections.Generic;
using Foam;
using Mocha.Mediator;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record AlreadyArchived(int Id);

[Step]
public sealed partial record ArchiveProject(int Id) : ICommand<ArchiveProject.Result>
{
    private Result<Foam.Unit> Execute(HashSet<int> archived) => archived.Add(Id) ? Ok() : Error(new AlreadyArchived(Id));
}
```

## A command without a response produces a value

`AddProject` produces the new count. `ICommand` cannot return that count.

```csharp
using System.Collections.Generic;
using Foam;
using Mocha.Mediator;
using static Foam.Flow;

namespace ProjectTracker;

[Step]
public sealed partial record AddProject(string Title) : ICommand
{
    private Result<int> Execute(List<string> titles)
    {
        titles.Add(Title);
        return Ok(titles.Count);
    }
}
```

Use `ICommand<AddProject.Result>` to keep the count in the response.

```csharp
using System.Collections.Generic;
using Foam;
using Mocha.Mediator;
using static Foam.Flow;

namespace ProjectTracker;

[Step]
public sealed partial record AddProject(string Title) : ICommand<AddProject.Result>
{
    private Result<int> Execute(List<string> titles)
    {
        titles.Add(Title);
        return Ok(titles.Count);
    }
}
```

## The response type does not match the success value

The query declares `string`, but `Execute` produces `int`.

```csharp
using System.Collections.Generic;
using Foam;
using Mocha.Mediator;
using static Foam.Flow;

namespace ProjectTracker;

[Step]
public sealed partial record GetProjectCount : IQuery<string>
{
    private Result<int> Execute(List<string> titles) => Ok(titles.Count);
}
```

Use `IQuery<GetProjectCount.Result>`. Since this step has no declared failures, `IQuery<int>` also works.

```csharp
using System.Collections.Generic;
using Foam;
using Mocha.Mediator;
using static Foam.Flow;

namespace ProjectTracker;

[Step]
public sealed partial record GetProjectCount : IQuery<GetProjectCount.Result>
{
    private Result<int> Execute(List<string> titles) => Ok(titles.Count);
}
```

If you intended to use the generated result, name it on the message itself: `IQuery<GetProjectCount.Result>`, not `IQuery<Result>` or another record's `Result`. An unresolved type can also produce a C# error.

# What not to do

Do not turn a declared failure into a default success just to keep the old response type. For example, an empty title cannot tell the caller that the project was missing. Keep the failure and expose it in the response.

# Related

- [FOAM602: Multiple message interfaces](./foam602.md): a step declares more than one Mocha message interface.
- [FOAM603: Message entry precondition](./foam603.md): a Mocha caller cannot establish a Foam entry condition.
- [Dispatch a step through Mocha](../hosting.md#mocha): choose a response type and consume the generated result.
