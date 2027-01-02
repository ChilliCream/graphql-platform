# Run a step from a Hot Chocolate resolver

Read [SKILL.md](SKILL.md) first. Use this page when a GraphQL query, mutation, object field or node lookup runs a step.
If `Result<T>` is ambiguous (CS0104, sometimes with FOAM103), qualify `Foam.Result<T>`. When the ASP.NET Core package imports `GreenDonut` implicitly, set `<HotChocolateGreenDonutImplicitUsings>disable</HotChocolateGreenDonutImplicitUsings>` in the project to disable just that import.

## Without support for returning steps

If your Hot Chocolate generator does not recognize Foam steps, register Foam with `services.AddFoam()`, inject `IStepExecutor` into the resolver and map each result. Keep the schema’s existing error contract. This example uses GraphQL errors and the model and steps from `src/Foam/examples/HotChocolate`:

```csharp
using HotChocolate;
namespace ProjectTracker;

public sealed class ProjectMutation
{
    public async Task<Project> RenameAsync(
        int id,
        string name,
        [Service] IStepExecutor executor,
        CancellationToken cancellationToken)
        => await executor.ExecuteAsync(new RenameProject(id, name), cancellationToken) switch
        {
            Project project => project,
            ProjectNotFound => throw new GraphQLException("The project was not found."),
            AccessDenied => throw new GraphQLException("You cannot change this project.")
        };
}
```

The rest of this page requires a generator that supports Foam. Return the step record from the resolver and let Hot Chocolate run it instead of injecting `IStepExecutor`.

## Set up both generators

Run both source generators in the resolver project. Use the Hot Chocolate build from the same source tree as the
`src/Foam/examples/HotChocolate` example. Its `HotChocolate.Types.Analyzers` generator declares a partial method for
Foam to implement for each step field. No released version of Hot Chocolate has that support yet.

Use the model and steps from that example. Register Foam once, with no extra integration package. The module name
`ProjectTypes` gives you `AddProjectTypes()`. In an ASP.NET Core server, use `AddGraphQLServer()` in place of
`AddGraphQL()` as in the [Hot Chocolate guide](../hot-chocolate.md).

```csharp
global using Foam;
global using HotChocolate;
global using HotChocolate.Types;
global using HotChocolate.Types.Relay;
using Microsoft.Extensions.DependencyInjection;

[assembly: Module("ProjectTypes")]

namespace ProjectTracker;

public static class ProjectRegistration
{
    public static void AddProjects(this IServiceCollection services)
    {
        services.AddSingleton<ProjectStore>();
        services.AddFoam();
        services.AddGraphQL()
            .AddProjectTypes()
            .AddGlobalObjectIdentification()
            .AddMutationConventions();
    }
}

[QueryType]
public static partial class ProjectQueries
{
    public static Projects.GetById GetProject([ID<Project>] int id) => Projects.GetById(id);
}

[MutationType]
public static partial class ProjectMutations
{
    [GraphQLName("renameProject")]
    public static RenameProject Rename([ID<Project>] int id, string name) => new RenameProject(id, name);
}

[ObjectType<Project>]
public static partial class ProjectNode
{
    [NodeResolver]
    public static Projects.GetById GetProject(int id) => Projects.GetById(id);

    public static Projects.GetTasks GetTasks([Parent] Project project) => Projects.GetTasks(project.Id);
}
```

## Choose the member

Use a class that Hot Chocolate's source generator handles. A plain class alone does not generate the field.

| Member                                         | What the schema shows in this example                             |
| ---------------------------------------------- | ----------------------------------------------------------------- |
| Method on `[QueryType]` or a `[Query]` method  | `project(id: ID!): Project!`                                      |
| `[MutationType]` class or `[Mutation]` method  | `renameProject` returns `RenameProjectPayload!`                   |
| `[ObjectType<Project>]` method with `[Parent]` | `tasks: [ProjectTask!]!` on `Project`                             |
| `[NodeResolver]` on the object type            | `node(id: ID!): Node` can return a `Project`                      |

- With global object identification, mark ID arguments with `[ID<T>]` to decode the client's global ID.
  The node resolver already receives the local ID. Keep one `[NodeResolver]` per class: only the last one runs.
- Keep the lookup and the check separate in `RenameProject`: `from project in Projects.GetById(Id)` then
  `where Projects.CanWrite(project)`. Declare errors in the leaf where they happen, not with `[Error<...>]` on the resolver.
  With mutation conventions, Foam adds `ProjectNotFound` and `AccessDenied` to the `RenameProjectError` union.

## Find a failure

Queries, object fields, node lookups and mutations without conventions report GraphQL errors. For a declared error
record, look for its type name in `extensions.code` and its `message`, not its other properties.

| Mutation failure with conventions               | What the client receives                                         |
| ----------------------------------------------- | ---------------------------------------------------------------- |
| Declared error record                           | Payload error with `message` and the fields the schema exposes   |
| `ValidationFailed`                              | Payload error with only `message`                                |
| Error also used as an ordinary output type      | Payload if `string Message` is non-nullable, else GraphQL error  |
| Non-string `Message` or no GraphQL object type  | GraphQL error                                                    |
| String, number or undeclared error              | GraphQL error with `The step failed.`                            |
| Exception thrown or returned as an error        | GraphQL error without the exception text                         |

Write a public, readable `string Message` for the client. If absent, null or blank, Foam uses the name instead:
`ProjectNotFound` becomes `Project not found.` Foam never sends exception text as the error message.

## Fix the resolver

- **[FOAM604](../diagnostics/foam604.md):** use `new RenameProject(id, name)` instead of calling the resolver itself.
  Keep the field name with `[GraphQLName("renameProject")]`.
- **[FOAM606](../diagnostics/foam606.md):** return a value, not `Unit`. Return the changed project or its ID.
- **[FOAM607](../diagnostics/foam607.md):** return one non-generic step record from a method. Wrap a generic step
  in a composition. For a list, return one step whose value is the collection.
- **[FOAM608](../diagnostics/foam608.md) is a warning.** Make value and error types accessible to generated code.
  Reference their assemblies and replace obsolete types. An unusable value prevents execution. An unusable error
  drops out of the payload and gives a GraphQL error with its code and `The step failed.`

```csharp
namespace ProjectTracker;

[MutationType]
public static partial class InvalidMutations
{
    // Wrong: FOAM604
    public static RenameProject RenameProject(int id, string name) => RenameProject(id, name);

    // Wrong: FOAM606
    public static Projects.CanWrite Check(Project project) => Projects.CanWrite(project);
}

[Step]
public sealed partial record LoadAll<T>
{
    private List<T> Execute() => [];
}

[QueryType]
public static partial class InvalidQueries
{
    // Wrong: FOAM607
    public static IStep<Project> GetById(int id) => Projects.GetById(id);

    // Wrong: FOAM607
    public static LoadAll<Project> GetAll() => new LoadAll<Project>();

    // Wrong: FOAM607
    public static Projects.GetById[] GetPair() => [Projects.GetById(1), Projects.GetById(2)];

    // Wrong: FOAM607
    public static Projects.GetById First => Projects.GetById(1);

    // Wrong: FOAM608
    [Obsolete]
    public static FindProject Find(int id) => new FindProject(id);
}

[Obsolete]
public sealed record MissingProject(int Id);

[Obsolete]
[Step]
public sealed partial record FindProject(int Id)
{
    private Result<Project> Execute(ProjectStore store)
        => store.Find(Id) is { } project ? Flow.Ok(project) : Flow.Error(new MissingProject(Id));
}
```
