---
title: "FOAM602"
metaTitle: "FOAM602: Multiple message interfaces - Foam"
description: "Multiple message interfaces: what this Foam build error means and how to fix it."
---

**Multiple message interfaces.** This is a build error.

# What you saw

```text wrap
'SetProjectCount' declares multiple Mocha message interfaces. Found 'Mocha.Mediator.ICommand<int>, Mocha.Mediator.IQuery<int>'. Keep one message interface per step. Move the other contract to its own message record. See https://chillicream.com/docs/foam/diagnostics/foam602 or docs/diagnostics/foam602.md in the Foam package.
```

# Why it fires

A step can implement at most one Mocha mediator message contract: `ICommand`, `ICommand<T>`, or `IQuery<T>`. Foam cannot generate an unambiguous handler for the step when more than one contract specifies how Mocha dispatches it or what it returns.

# How to fix it

## Multiple interfaces on the step

`SetProjectCount` changes the count, but its declaration makes it both a command and a query. Two distinct response types of the same generic interface also count as separate contracts.

```csharp
using Foam;
using Mocha.Mediator;
using static Foam.Flow;

namespace Projects;

public sealed class ProjectCounter
{
    public int Count { get; set; }
}

[Step]
public sealed partial record SetProjectCount(int Count) : ICommand<int>, IQuery<int>
{
    private Result<int> Execute(ProjectCounter counter) => Ok(counter.Count = Count);
}
```

Keep the write on the command. Move the query contract to a record that reads the count.

```csharp
using Foam;
using Mocha.Mediator;
using static Foam.Flow;

namespace Projects;

public sealed class ProjectCounter
{
    public int Count { get; set; }
}

[Step]
public sealed partial record SetProjectCount(int Count) : ICommand<int>
{
    private Result<int> Execute(ProjectCounter counter) => Ok(counter.Count = Count);
}

[Step]
public sealed partial record GetProjectCount : IQuery<int>
{
    private Result<int> Execute(ProjectCounter counter) => Ok(counter.Count);
}
```

## A contract inherited through another interface

`IProjectCountQuery` already inherits `IQuery<int>`, so adding `ICommand<int>` gives this step two contracts.

```csharp
using Foam;
using Mocha.Mediator;
using static Foam.Flow;

namespace Projects;

public interface IProjectCountQuery : IQuery<int>;

public sealed class ProjectCounter
{
    public int Count { get; set; }
}

[Step]
public sealed partial record GetProjectCount : IProjectCountQuery, ICommand<int>
{
    private Result<int> Execute(ProjectCounter counter) => Ok(counter.Count);
}
```

Keep only the query contract on the read step. Put the command on its own record.

```csharp
using Foam;
using Mocha.Mediator;
using static Foam.Flow;

namespace Projects;

public interface IProjectCountQuery : IQuery<int>;

public sealed class ProjectCounter
{
    public int Count { get; set; }
}

[Step]
public sealed partial record GetProjectCount : IProjectCountQuery
{
    private Result<int> Execute(ProjectCounter counter) => Ok(counter.Count);
}

[Step]
public sealed partial record SetProjectCount(int Count) : ICommand<int>
{
    private Result<int> Execute(ProjectCounter counter) => Ok(counter.Count = Count);
}
```

# Related

- [FOAM601: Incompatible message response](./foam601.md): the message response cannot represent the step's outcome.
- [FOAM603: Message entry precondition](./foam603.md): Mocha dispatch cannot establish an entry condition.
- [Dispatch a step through Mocha](../hosting.md#mocha): choose a message interface and register the generated handler.
