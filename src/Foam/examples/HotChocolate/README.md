# GraphQL API with Hot Chocolate

<!-- spell-checker:ignore Jvam -->

This Hot Chocolate server has resolvers that return a Foam step. Each field gets the type of the value that its step returns, and Hot Chocolate runs the step when a client asks for the field. The example shows a query field, two mutation fields, a field of an object type and a node resolver.

The server starts with two projects each time it runs. Project 1 is called Draft and can be changed. Project 2 is called Locked and is read-only.

## Run the server

From `src/Foam`, use the .NET 11 SDK.

```sh
dotnet run --project examples/HotChocolate -- --urls http://127.0.0.1:5080
```

In another shell, send a request. The server answers with `{"data":{"project":{"name":"Draft"}}}`.

```sh
curl -H 'Content-Type: application/json' \
  -d '{"query":"{ project(id: \"UHJvamVjdDox\") { name } }"}' http://127.0.0.1:5080/graphql
```

`UHJvamVjdDox` is the global ID of project 1, `UHJvamVjdDoy` is project 2, and `UHJvamVjdDoz` is project 3, which does not exist.

## Return a step from a resolver

[ProjectQueries](Types/ProjectQueries.cs) has one query field. `GetProjectById(id)` creates the step, and the resolver returns it.

```csharp
[QueryType]
public static partial class ProjectQueries
{
    public static GetProjectById GetProject([ID<Project>] int id) => GetProjectById(id);
}
```

[ProjectNode](Types/ProjectNode.cs) adds the field `tasks` to the type `Project`. Its node resolver loads a project for the field `node`.

```csharp
[ObjectType<Project>]
public static partial class ProjectNode
{
    [NodeResolver]
    public static GetProjectById GetProject(int id) => GetProjectById(id);

    public static GetProjectTasks GetTasks([Parent] Project project) => GetProjectTasks(project.Id);
}
```

[Program.cs](Program.cs) registers Foam with `AddFoam()` and the GraphQL types with `AddProjectTypes()`. The integration needs no other call. Both source generators run in this project: Hot Chocolate's generator creates the types, and Foam's generator adds the code that runs the steps.

The answers below come from a server that was just started and got the requests in this order. This query reads a project and its tasks:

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

This one uses the node resolver:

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

```json
{
  "data": {
    "node": {
      "id": "UHJvamVjdDoy",
      "name": "Locked",
      "writable": false
    }
  }
}
```

## Change a project

[RenameProject](Steps/RenameProject.cs) loads the project, checks it and saves the new name. [DeleteProject](Steps/DeleteProject.cs) uses the same lookup and the same check, and returns the deleted project, because a GraphQL field needs a value.

```csharp
private IStep<Project> Execute()
    => from project in GetProjectById(Id)
       where CanWrite(project)
       from updated in Rename(project, Name)
       select updated;
```

[ProjectMutations](Types/ProjectMutations.cs) returns both steps. The method is called `Rename` because a method called `RenameProject` would call itself instead of creating the step. `[GraphQLName]` sets the name of the field.

```csharp
[MutationType]
public static partial class ProjectMutations
{
    [GraphQLName("renameProject")]
    public static RenameProject Rename([ID<Project>] int id, string name) => RenameProject(id, name);

    [GraphQLName("deleteProject")]
    public static DeleteProject Delete([ID<Project>] int id) => DeleteProject(id);
}
```

```graphql
mutation {
  renameProject(input: { id: "UHJvamVjdDox", name: "Launch" }) {
    project {
      id
      name
    }
    errors {
      __typename
    }
  }
}
```

```json
{
  "data": {
    "renameProject": {
      "project": {
        "id": "UHJvamVjdDox",
        "name": "Launch"
      },
      "errors": null
    }
  }
}
```

## Payload errors and GraphQL errors

The steps can fail with two error records, `ProjectNotFound` and `AccessDenied`. Foam knows them from the steps, so no resolver lists them. Where a client finds an error depends on the field.

### A mutation has payload errors

`AddMutationConventions()` gives each mutation a payload with a list of errors. Foam adds the error records of the step to that list, as `union RenameProjectError = AccessDenied | ProjectNotFound` in [schema.graphql](schema.graphql). Project 2 is read-only, so this mutation is denied. The answer has no GraphQL error:

```graphql
mutation {
  renameProject(input: { id: "UHJvamVjdDoy", name: "Launch" }) {
    project {
      name
    }
    errors {
      __typename
      ... on Error {
        message
      }
      ... on AccessDenied {
        id
      }
    }
  }
}
```

```json
{
  "data": {
    "renameProject": {
      "project": null,
      "errors": [
        {
          "__typename": "AccessDenied",
          "message": "Access denied.",
          "id": "UHJvamVjdDoy"
        }
      ]
    }
  }
}
```

`AccessDenied` has no property `Message`, so Foam makes the message from the name of the record. A missing project is a payload error too:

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

### A query has GraphQL errors

A query field has no payload, so the schema has no place for the errors of its step. The same `ProjectNotFound` is a GraphQL error here, and its code is the name of the record:

```graphql
{
  project(id: "UHJvamVjdDoz") {
    name
  }
}
```

```json
{
  "errors": [
    {
      "message": "Project not found.",
      "path": [
        "project"
      ],
      "extensions": {
        "code": "ProjectNotFound"
      }
    }
  ],
  "data": null
}
```

`data` is `null` because the field has the type `Project!`. The fields of an object type and node resolvers report errors in the same way as a query.

An exception that a step throws is always a GraphQL error, also in a mutation, and its text is not sent to the client. The same is true for an error that is only a text or a number, such as `Error("empty")`.

## Delete a project

```graphql
mutation {
  deleteProject(input: { id: "UHJvamVjdDox" }) {
    project {
      id
      name
    }
    errors {
      __typename
    }
  }
}
```

```json
{
  "data": {
    "deleteProject": {
      "project": {
        "id": "UHJvamVjdDox",
        "name": "Launch"
      },
      "errors": null
    }
  }
}
```

## Run the smoke test

From `src/Foam`, build in Release and run the script. It needs `curl` and `jq`. It starts a fresh server on a free port, sends every request of this page in order, and stops the server. It fails when the schema differs from `schema.graphql`, or when an answer differs from this page.

```sh
dotnet build examples/HotChocolate -c Release
sh examples/HotChocolate/smoke-test.sh
```

If you change the schema on purpose, run the server and save the new one.

```sh
curl -o examples/HotChocolate/schema.graphql http://127.0.0.1:5080/graphql/schema.graphql
```
