---
title: "FOAM607"
metaTitle: "FOAM607: Resolver that hides its step - Foam"
description: "Resolver that hides its step: what this Foam build error means and how to fix it."
---

**Resolver that hides its step.** This is a build error.

# What you saw

```text wrap
Foam cannot generate the field of 'ProjectQueries.GetProject'. 'IStep<Project>' does not list the errors of the step. Return the step record itself, such as 'GetById'. See https://chillicream.com/docs/foam/diagnostics/foam607 or docs/diagnostics/foam607.md in the Foam package.
```

The first sentence is always the same. The rest names the cause and the edit for your resolver.

# Why it fires

A Hot Chocolate resolver can return a step, and Foam then generates the code that runs it. For that, Foam has to know the value and the errors of the step from the return type alone. It knows them when a method returns one `[Step]` record without type parameters, directly or in a `Task<T>` or `ValueTask<T>`.

With any other return type, the code would compile without FOAM607, but the GraphQL schema would fail when your application starts.

Foam reports this for queries, mutations and the fields of an object type. It leaves a resolver alone if you configure the field yourself, with `[GraphQLType]` or with your own attribute that derives from `ObjectFieldDescriptorAttribute`. That code then has to run the step.

# How to fix it

All examples use these steps:

```csharp
using System.Collections.Generic;
using System.Collections.Immutable;
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record Project(int Id);

public static partial class Projects
{
    [Step]
    public readonly partial record struct GetById(int Id)
    {
        private Project Execute() => new(Id);
    }
}

public static partial class Projects
{
    [Step]
    public sealed partial record GetAll
    {
        private List<Project> Execute() => [new(1), new(2)];
    }
}

public static partial class Operators
{
    [Step]
    public sealed partial record Transaction<T>(IStep<T> Next)
    {
        private IStep<T> Execute() => Next;
    }
}

public static partial class Projects
{
    [Step]
    public sealed partial record LoadAll<T>
    {
        private List<T> Execute() => [];
    }
}
```

## The resolver returns an interface

`IStep<Project>` says which value the step returns, but not how it can fail:

```csharp
using Foam;
using HotChocolate.Types;

namespace ProjectTracker;

[QueryType]
public static partial class ProjectQueries
{
    public static IStep<Project> GetProject(int id) => Projects.GetById(id);
}
```

Return the step record itself:

```csharp
using HotChocolate.Types;

namespace ProjectTracker;

[QueryType]
public static partial class ProjectQueries
{
    public static Projects.GetById GetProject(int id) => Projects.GetById(id);
}
```

## The resolver returns a generic wrapper

`Transaction<Project>` runs another step. Its type does not say which one, so the errors of that step are missing:

```csharp
using HotChocolate.Types;

namespace ProjectTracker;

[QueryType]
public static partial class ProjectQueries
{
    public static Operators.Transaction<Project> GetProject(int id) => Operators.Transaction(Projects.GetById(id));
}
```

Move the expression into a step of its own, and return that step:

```csharp
using Foam;
using HotChocolate.Types;

namespace ProjectTracker;

[Step]
public sealed partial record GetProjectInTransaction(int Id)
{
    private IStep<Project> Execute() => Operators.Transaction(Projects.GetById(Id));
}

[QueryType]
public static partial class ProjectQueries
{
    public static GetProjectInTransaction GetProject(int id) => new GetProjectInTransaction(id);
}
```

## The resolver returns another generic step

Foam does not generate a field for a step with type parameters, even if it runs no other step:

```csharp
using HotChocolate.Types;

namespace ProjectTracker;

[QueryType]
public static partial class ProjectQueries
{
    public static Projects.LoadAll<Project> GetAllProjects() => Projects.LoadAll<Project>();
}
```

Give the expression a step without type parameters:

```csharp
using System.Collections.Generic;
using Foam;
using HotChocolate.Types;

namespace ProjectTracker;

[Step]
public sealed partial record LoadProjects
{
    private IStep<List<Project>> Execute() => Projects.LoadAll<Project>();
}

[QueryType]
public static partial class ProjectQueries
{
    public static LoadProjects GetAllProjects() => new LoadProjects();
}
```

## The step can be null

`Projects.GetById` is a struct, so `Projects.GetById?` is another type, and there may be no step to run:

```csharp
using HotChocolate.Types;

namespace ProjectTracker;

[QueryType]
public static partial class ProjectQueries
{
    public static Projects.GetById? GetProject(int id) => id > 0 ? Projects.GetById(id) : null;
}
```

Always return a step, and let the step decide that there is no value:

```csharp
using Foam;
using HotChocolate.Types;

namespace ProjectTracker;

public static partial class Projects
{
    [Step]
    public readonly partial record struct FindById(int Id)
    {
        private Project? Execute() => Id > 0 ? new Project(Id) : null;
    }
}

[QueryType]
public static partial class ProjectQueries
{
    public static Projects.FindById GetProject(int id) => Projects.FindById(id);
}
```

The field is then nullable in the schema.

## The resolver returns several steps

A field runs one step, not a list of them:

```csharp
using System.Collections.Generic;
using System.Linq;
using HotChocolate.Types;

namespace ProjectTracker;

[QueryType]
public static partial class ProjectQueries
{
    public static List<Projects.GetById> GetProjectsByIds(int[] ids) => [.. ids.Select(id => Projects.GetById(id))];
}
```

Let one step run the others with `ForEach`:

```csharp
using System.Collections.Immutable;
using Foam;
using HotChocolate.Types;
using static Foam.Flow;

namespace ProjectTracker;

[Step]
public sealed partial record LoadProjectsByIds(ImmutableArray<int> Ids)
{
    private IStep<ImmutableArray<Project>> Execute() => ForEach(Ids, id => Projects.GetById(id));
}

[QueryType]
public static partial class ProjectQueries
{
    public static LoadProjectsByIds GetProjectsByIds(int[] ids) => new LoadProjectsByIds([.. ids]);
}
```

## A property returns the step

Foam runs a step only from a method:

```csharp
using HotChocolate.Types;

namespace ProjectTracker;

[QueryType]
public static partial class ProjectQueries
{
    public static Projects.GetAll AllProjects => Projects.GetAll();
}
```

Write a method. Hot Chocolate leaves out the `Get` at the start of its name, so the field is still called `allProjects`:

```csharp
using HotChocolate.Types;

namespace ProjectTracker;

[QueryType]
public static partial class ProjectQueries
{
    public static Projects.GetAll GetAllProjects() => Projects.GetAll();
}
```

# Related

- [FOAM606: Resolver without a value](./foam606.md): the step that the resolver returns has no value.
- [FOAM604: Method that calls itself](./foam604.md): the resolver has the same name as the step it returns.
- [ForEach](../composition/for-each.md): run a step for each item of a list.
