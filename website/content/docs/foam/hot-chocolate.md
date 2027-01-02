---
title: "Hot Chocolate"
description: "Return a Foam step from a Hot Chocolate resolver and see how a client receives the value or an error on a query, mutation or object field."
---

A Hot Chocolate resolver can return a Foam step, and Hot Chocolate runs it. This page shows how to look up a project, rename it and load its tasks. You'll also see why a missing project appears in the payload of a mutation but in the list of GraphQL errors on a query.

# Set up

The resolver creates a step, but the client wants to read its value. Two source generators make that possible. Hot Chocolate generates the field and its arguments. Foam supplies the type of the step's value and the code that runs the step.

Both generators must run in the project that contains the resolvers. Use the Hot Chocolate build from the same source tree as the `src/Foam/examples/HotChocolate` example. Its `HotChocolate.Types.Analyzers` generator declares a partial method for Foam to implement for each step field. No released version of Hot Chocolate has that support yet.

If your server already uses Hot Chocolate and Foam, you need no integration package or extra registration. Register Foam as usual with `builder.Services.AddFoam()`. The example also registers `ProjectStore`, the service that the steps use to read and save projects.

To give the method that registers the GraphQL types a predictable name, the example puts this attribute in `ModuleInfo.cs`:

```csharp
[assembly: Module("ProjectTypes")]
```

In `Program.cs`, the example calls `AddProjectTypes()` after `AddGraphQLServer()`. It then calls `AddGlobalObjectIdentification()` so that clients can identify a project across fields, and `AddMutationConventions()` so that each mutation has an input and a payload.

# Query fields

`Projects.GetById` looks up a project by its integer ID. It can return a `Project` or fail with `ProjectNotFound`. To expose the lookup as a query, return the step record from the resolver:

```csharp
namespace ProjectTracker;

[QueryType]
public static partial class ProjectQueries
{
    public static Projects.GetById GetProject([ID<Project>] int id) => Projects.GetById(id);
}
```

The first `Projects.GetById` is the return type. The second is a call to the [factory](./writing-steps.md) that creates the step. Hot Chocolate runs it when the client asks for `project`. The client sees the value type, `Project!`, not the step record.

`[ID<Project>]` lets Hot Chocolate turn the global ID in the request into the integer that the lookup expects. In the example, the following ID identifies project 1, which starts out with the name `Draft`:

```graphql
{
  project(id: "UHJvamVjdDox") {
    id
    name
    tasks {
      title
      done
    }
  }
}
```

# Object fields and node resolvers

The lookup returns just the project. To load its tasks only when a client asks for them, give `tasks` its own resolver. Hot Chocolate passes the project to the parameter marked `[Parent]`, so the second step can use its ID.

```csharp
namespace ProjectTracker;

[ObjectType<Project>]
public static partial class ProjectNode
{
    [NodeResolver]
    public static Projects.GetById GetProject(int id) => Projects.GetById(id);

    public static Projects.GetTasks GetTasks([Parent] Project project) => Projects.GetTasks(project.Id);
}
```

Here is the answer to the query above. `Projects.GetTasks` returns an array of tasks, so the client can select fields on each task.

```json
{
  "data": {
    "project": {
      "id": "UHJvamVjdDox",
      "name": "Draft",
      "tasks": [
        {
          "title": "Write the plan",
          "done": true
        },
        {
          "title": "Book the room",
          "done": false
        }
      ]
    }
  }
}
```

The other method, marked `[NodeResolver]`, reuses the original lookup. A client that has a global ID can ask for `node` instead of `project`. Hot Chocolate uses the ID to choose the node resolver and passes it the local ID. This query reads project 2, which is read-only:

```graphql
{
  node(id: "UHJvamVjdDoy") {
    id
    ... on Project {
      name
      writable
    }
  }
}
```

# Load many keys with a DataLoader

A step can take a DataLoader as a parameter of `Execute`, like any other service. A DataLoader collects the keys that several fields ask for so it can load them in one call.

A query for 50 projects and their tasks runs `Projects.GetTasks` 50 times. If the step calls a task service directly, that's 50 calls. With a DataLoader, each step still asks for the tasks of one project, but the service gets a list of project IDs.

Here, `ITaskClient` fetches the tasks for a list of IDs and returns them grouped by project. Hot Chocolate generates `ITasksByProjectIdDataLoader` from the method marked `[DataLoader]`. You can put that method in the same project as the step.

```csharp
using GreenDonut;

namespace ProjectTracker;

public interface ITaskClient
{
    Task<Dictionary<int, ProjectTask[]>> GetTasksAsync(
        IReadOnlyList<int> projectIds, CancellationToken cancellationToken);
}

public static class TaskLoaders
{
    [DataLoader]
    internal static async Task<Dictionary<int, ProjectTask[]>> GetTasksByProjectIdAsync(
        IReadOnlyList<int> projectIds,
        ITaskClient client,
        CancellationToken cancellationToken)
        => await client.GetTasksAsync(projectIds, cancellationToken);
}
```

`AddProjectTypes()` registers the DataLoader. Register your own implementation of `ITaskClient`, then have `Projects.GetTasks` pass the project ID to the loader. The resolver stays the same.

```csharp
using Foam;

namespace ProjectTracker;

public static partial class Projects
{
    [Step]
    public readonly partial record struct GetTasks(int ProjectId)
    {
        private async Task<ProjectTask[]> Execute(
            ITasksByProjectIdDataLoader tasks,
            CancellationToken cancellationToken)
            => await tasks.LoadAsync(ProjectId, cancellationToken) ?? [];
    }
}
```

This query asks for the tasks of two projects. If Hot Chocolate batches the two lookups, `ITaskClient` gets IDs 1 and 2 in one call.

```graphql
{
  draft: project(id: "UHJvamVjdDox") {
    tasks {
      title
    }
  }
  locked: project(id: "UHJvamVjdDoy") {
    tasks {
      title
    }
  }
}
```

Hot Chocolate batches keys that arrive close together. If one field is slow, the service may get two calls instead. The answer stays the same.

Steps that run at the same time with `WhenAll` or `ParallelForEach` can share a batch too. `ForEach` waits for each item to finish before it starts the next, so it makes a separate call for each new key.

A DataLoader caches what it loads until the request ends. If the same request changes the data, a later read can still return the old value. For a read before a write, use a step without a DataLoader.

Outside a GraphQL request, for example in a background job, Green Donut sends each batch immediately by default. `ParallelForEach` can then make many small calls. Write a step that takes all the IDs instead.

# Mutation fields and the error union

Renaming a project starts with the same lookup, but finding the project isn't enough. The operation also needs to check that the project is writable before saving the new name. The [composition](./composition/index.md) keeps those steps together:

```csharp
using Foam;

namespace ProjectTracker;

[Step]
public sealed partial record RenameProject(int Id, string Name)
{
    private IStep<Project> Execute()
        => from project in Projects.GetById(Id)
           where Projects.CanWrite(project)
           from updated in Projects.Write.Rename(project, Name)
           select updated;
}
```

`Execute` returns a plan of type `IStep<Project>`. The resolver returns `RenameProject` itself. That distinction matters because the record tells Foam which errors the operation can return. The lookup can fail with `ProjectNotFound`, and the check can fail with `AccessDenied`. The resolver doesn't need to list either one.

Return the composition rather than `Projects.Write.Rename`: returning a step that declares `Requires` directly from a resolver reports [FOAM410](./diagnostics/foam410.md#a-hot-chocolate-resolver-returns-a-guarded-step).

```csharp
namespace ProjectTracker;

[MutationType]
public static partial class ProjectMutations
{
    [GraphQLName("renameProject")]
    public static RenameProject Rename([ID<Project>] int id, string name) => new RenameProject(id, name);

    [GraphQLName("deleteProject")]
    public static DeleteProject Delete([ID<Project>] int id) => new DeleteProject(id);
}
```

With mutation conventions, Hot Chocolate puts the result in a payload. The `project` field holds the updated project on success. The `errors` field lets the client ask for details of an expected failure. Foam adds the two error records to the union in the schema:

```graphql
type RenameProjectPayload {
  project: Project
  errors: [RenameProjectError!]
}

union RenameProjectError = AccessDenied | ProjectNotFound
```

For example, try to rename project 3, which doesn't exist. Both error records mark their ID with `[property: ID<Project>]`, so the client can match the ID on the error to the one it sent.

```graphql
mutation {
  renameProject(input: { id: "UHJvamVjdDoz", name: "Launch" }) {
    project {
      name
    }
    errors {
      __typename
      ... on ProjectNotFound {
        id
        message
      }
    }
  }
}
```

The mutation returns a payload, not a top-level GraphQL error:

```json
{
  "data": {
    "renameProject": {
      "project": null,
      "errors": [
        {
          "__typename": "ProjectNotFound",
          "id": "UHJvamVjdDoz",
          "message": "Project not found."
        }
      ]
    }
  }
}
```

# What a failed query field returns

The same lookup can fail on a query. This time the field returns a project directly, so there is no payload in which to put `ProjectNotFound`.

```graphql
{
  project(id: "UHJvamVjdDoz") {
    name
  }
}
```

Hot Chocolate reports a GraphQL error. The path identifies the field. Foam supplies the error type's name as `extensions.code` and a `message`, but none of the record's other properties, not even `id`.

```json
{
  "errors": [
    {
      "message": "Project not found.",
      "path": ["project"],
      "extensions": {
        "code": "ProjectNotFound"
      }
    }
  ],
  "data": null
}
```

The `project` field has type `Project!`, so it cannot be `null`. The error reaches the root of the query and `data` is `null`. Object fields and node resolvers report errors the same way, but the `node` field is nullable. If the client looks up the missing project through `node`, only `node` is `null`.

# The message of an error

`ProjectNotFound` has no `Message` property. Foam turns the name into the sentence `Project not found.` To supply your own text, give the error record a public, readable `string Message` property. Write it for the client. If the message is missing, `null` or blank, Foam uses the name instead. Foam never sends the text of an exception as the error message.

Even with mutation conventions, not every failure belongs in a payload. Use this table to decide where to look for a failure of a mutation step:

| Failure                                                                      | What the client receives                                                              |
| ---------------------------------------------------------------------------- | ------------------------------------------------------------------------------------- |
| A declared error record such as `AccessDenied`                               | A payload error with `message` and the fields the schema exposes.                     |
| `ValidationFailed`                                                           | A payload error with only `message`.                                                  |
| An error also used as an ordinary output type                                | A payload error if it has a non-nullable `string Message`; otherwise a GraphQL error. |
| An error with a non-string `Message`, or one that cannot be a GraphQL object | A GraphQL error.                                                                      |
| A string, a number or an error the step did not declare                      | A GraphQL error with the message `The step failed.`                                   |
| An exception thrown by the step or returned as an error                      | A GraphQL error, without the exception text.                                          |

Without mutation conventions, a failed mutation field reports a GraphQL error just like a query field.

# Names of resolvers

Qualify grouped factories and use `new` for top-level steps. In the query, `GetProject` calls `Projects.GetById(id)`. In the mutation, `new RenameProject(id, name)` creates the step instead of calling the resolver. `[GraphQLName("renameProject")]` keeps the field name that clients use. See [FOAM604](./diagnostics/foam604.md#rename-a-hot-chocolate-resolver-and-keep-its-field).

# Limits

| Area                | What to use                                                                                                                                                    |
| ------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Resolver            | Use a class that Hot Chocolate's source generator handles, such as `[QueryType]`, `[MutationType]` or `[ObjectType<T>]`.                                       |
| Return type         | Return one non-generic step record from a method, not `IStep<T>`, a generic step, a list of steps or a property. See [FOAM607](./diagnostics/foam607.md).      |
| Result              | The step must return a value. For example, `DeleteProject` returns the deleted project, not `Unit`. See [FOAM606](./diagnostics/foam606.md).                   |
| Lists               | Return a step whose value is a collection. `[UsePaging]`, `[UseProjection]`, `[UseFiltering]` and `[UseSorting]` work on the value.                            |
| Node resolvers      | Keep one `[NodeResolver]` per class. If there are several, Hot Chocolate uses the last one.                                                                    |
| Services            | By default, each query field has its own service scope.                                                                                                        |
| DataLoader          | Add `using GreenDonut;` for a [DataLoader](#load-many-keys-with-a-dataloader). Foam disables the global import to avoid a conflict over `Result<T>`.           |
| Assembly references | A type available only through an `extern alias` in a type class fails to compile in Hot Chocolate's generated file, whether it's a step or an ordinary record. |
| Nullability         | With the compiler feature `nullablePublicOnly`, a dictionary nested in a dictionary's value keeps a nullable inner key and value.                              |
| Native AOT          | A step resolver has not been tested under Native AOT.                                                                                                          |

<!-- spell-checker:ignore Jvam -->
