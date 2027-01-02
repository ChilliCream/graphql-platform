---
title: "FOAM606"
metaTitle: "FOAM606: Resolver without a value - Foam"
description: "Resolver without a value: what this Foam build error means and how to fix it."
---

**Resolver without a value.** This is a build error.

# What you saw

```text wrap
'ProjectMutations.Delete' returns 'DeleteProject', which has no value. A GraphQL field needs one. Return a value from the step, such as the deleted entity or its id. See https://chillicream.com/docs/foam/diagnostics/foam606 or docs/diagnostics/foam606.md in the Foam package.
```

# Why it fires

A Hot Chocolate resolver can return a step. The GraphQL field then has the type of the value that the step returns on success. A step that returns `Result<Unit>`, `IStep<Unit>` or nothing has no such value, so there is no type for the field.

Without FOAM606 the code would compile, and the GraphQL schema would fail when your application starts.

Foam reports this for queries, mutations and the fields of an object type.

# How to fix it

## Return what the step changed

`DeleteProject` only says that it succeeded:

```csharp
using System.Collections.Generic;
using Foam;
using HotChocolate;
using HotChocolate.Types;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record Project(int Id, string Name);

public sealed record ProjectNotFound(int Id);

[Step]
public sealed partial record DeleteProject(int Id)
{
    private Result<Unit> Execute(Dictionary<int, Project> projects)
        => projects.Remove(Id) ? Ok() : Error(new ProjectNotFound(Id));
}

[MutationType]
public static partial class ProjectMutations
{
    [GraphQLName("deleteProject")]
    public static DeleteProject Delete(int id) => new DeleteProject(id);
}
```

Return the deleted project. A client can then read its name or remove it from a cache:

```csharp
using System.Collections.Generic;
using Foam;
using HotChocolate;
using HotChocolate.Types;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record Project(int Id, string Name);

public sealed record ProjectNotFound(int Id);

[Step]
public sealed partial record DeleteProject(int Id)
{
    private Result<Project> Execute(Dictionary<int, Project> projects)
        => projects.Remove(Id, out var project) ? Ok(project) : Error(new ProjectNotFound(Id));
}

[MutationType]
public static partial class ProjectMutations
{
    [GraphQLName("deleteProject")]
    public static DeleteProject Delete(int id) => new DeleteProject(id);
}
```

## Keep the step and add a value in a composition

Other steps may use a step that has no value, or it may come from another project. Leave it as it is, and return a composition that ends with a value:

```csharp
using System.Collections.Generic;
using Foam;
using HotChocolate;
using HotChocolate.Types;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record Project(int Id, string Name);

public sealed record ProjectNotFound(int Id);

public static partial class Projects
{
    [Step]
    public sealed partial record GetById(int Id)
    {
        private Result<Project> Execute(Dictionary<int, Project> projects)
            => projects.TryGetValue(Id, out var project) ? Ok(project) : Error(new ProjectNotFound(Id));
    }
}

public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public sealed partial record Remove(Project Project)
        {
            private void Execute(Dictionary<int, Project> projects) => projects.Remove(Project.Id);
        }
    }
}

[Step]
public sealed partial record DeleteProject(int Id)
{
    private IStep<Project> Execute() => Projects.GetById(Id).Do(project => Projects.Write.Remove(project));
}

[MutationType]
public static partial class ProjectMutations
{
    [GraphQLName("deleteProject")]
    public static DeleteProject Delete(int id) => new DeleteProject(id);
}
```

`Do` runs `Projects.Write.Remove` and keeps the project.

# Related

- [FOAM604: Method that calls itself](./foam604.md): the resolver has the same name as the step it returns.
- [FOAM208: Discarded success value](./foam208.md): the opposite case, a composition that drops the value of a step.
