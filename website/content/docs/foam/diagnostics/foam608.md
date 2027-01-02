---
title: "FOAM608"
metaTitle: "FOAM608: Resolver type that Foam cannot use - Foam"
description: "Resolver type that Foam cannot use: what this Foam build warning means and how to fix it."
---

**Resolver type that Foam cannot use.** This is a build warning. Your build still succeeds.

# What you saw

```text wrap
When the step 'GetById' of 'ProjectQueries.GetProject' fails with 'ProjectLocked', the client only gets its code and the text 'The step failed.' The error type 'ProjectLocked' is in the assembly 'Projects.Errors', which this project does not reference. Reference that assembly. See https://chillicream.com/docs/foam/diagnostics/foam608 or docs/diagnostics/foam608.md in the Foam package.
```

The message names the step, the type and the reason. If the type belongs to the value of the step, the message starts with `Foam cannot run the step`.

# Why it fires

A Hot Chocolate resolver can return a step, and Foam then generates the code that runs it. That code uses the value type and the error types of the step. Your own code may never mention them, so your project can build even if generated code cannot use them. There are three common reasons:

- The type is in an assembly that your project does not reference.
- The type is not accessible from your project, for example because it is `internal`.
- The type is marked with `[Obsolete]`, `[Experimental]` or `[RequiresPreviewFeatures]`, so each use of it is reported. The same goes for the `Message` property of an error.

Foam leaves out such a type instead of generating code that does not compile. What happens then depends on the type:

- **An error type:** the client gets the name of the error as the code and the text `The step failed.` A mutation does not list the error in its payload.
- **The `Message` of an error:** the client gets a text that is made from the name of the error, such as `Project locked.`
- **The value type of a query, a mutation or a field of an object type:** Foam does not run the step. Hot Chocolate takes the step itself for the value, and the GraphQL schema fails when your application starts.
- **The value type of a node resolver of an object type:** Foam does not run the step. The application starts, but each request for such a node returns an error.

A value type with a plain `[Obsolete]`, with `[Experimental]` or with `[RequiresPreviewFeatures]` is no problem, because generated code can switch these warnings off. Foam runs the step and does not report FOAM608. Only `[Obsolete]` with `error: true` counts for a value.

Foam reports each type once per resolver. If it cannot use the value, it does not report the errors, because the step never runs.

# How to fix it

## Reference the assembly

The examples use three projects. `Projects.Errors` declares the error:

```csharp
namespace ProjectTracker;

public sealed record ProjectLocked(string Message);
```

`Projects.Domain` references it and declares the step:

```csharp
using Foam;
using static Foam.Flow;

namespace ProjectTracker;

public sealed record Project(int Id);

public static partial class Projects
{
    [Step]
    public readonly partial record struct GetById(int Id)
    {
        private Result<Project> Execute()
            => Id == 1 ? Ok(new Project(Id)) : Error(new ProjectLocked($"Project {Id} is locked."));
    }
}
```

The third project has the resolver and references only `Projects.Domain`:

```csharp
using HotChocolate.Types;

namespace ProjectTracker.Api;

[QueryType]
public static partial class ProjectQueries
{
    public static Projects.GetById GetProject(int id) => Projects.GetById(id);
}
```

Usually a project also gets the references of the projects that it references. A setting such as `DisableTransitiveProjectReferences` turns that off. Add the reference to the third project yourself:

```xml
<ItemGroup>
  <ProjectReference Include="../Projects.Errors/Projects.Errors.csproj" />
</ItemGroup>
```

The client then gets the message `Project 2 is locked.` instead of `The step failed.`

If the message says that the type is not in the referenced version of the assembly, your project uses another version than the step was built with. Reference the same version in both projects.

## Make the type accessible

Make an `internal` or nested `private` type `public`. If the type should stay `internal`, give your project access to it with `[InternalsVisibleTo]` in the assembly of the type.

## Use a type without the attribute

If the type is obsolete, its author usually names a replacement. Let the step return or fail with that type. If only `Message` is marked, let the step fail with an error whose `Message` has no such attribute.

## Accept the text

For an error, the code and the short text can be all that a client needs. Suppress the warning on that resolver:

```csharp
using HotChocolate.Types;

namespace ProjectTracker.Api;

[QueryType]
public static partial class ProjectQueries
{
#pragma warning disable FOAM608 // The client only needs the code.
    public static Projects.GetById GetProject(int id) => Projects.GetById(id);
#pragma warning restore FOAM608
}
```

`NoWarn` and `.editorconfig` can switch it off for the whole project. Do not suppress the warning for a value: the field does not work.

# If your project treats warnings as errors

With `TreatWarningsAsErrors`, FOAM608 stops the build. Reference the assembly, make the type accessible, or suppress the warning and accept the text. To keep it as a warning, exclude it in the project file:

```xml
<PropertyGroup>
  <WarningsNotAsErrors>$(WarningsNotAsErrors);FOAM608</WarningsNotAsErrors>
</PropertyGroup>
```

# Related

- [FOAM607: Resolver that hides its step](./foam607.md): the return type of the resolver does not say which step it is.
- [FOAM222: Type cannot be named in generated code](./foam222.md): the step itself uses a type that is less visible than the step.
