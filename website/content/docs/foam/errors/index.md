---
title: "Errors"
description: "Tell expected errors from exceptions in Foam, find the function that handles an error, and learn what the caller gets when a step throws."
---

An expected error is an outcome that a step returns because the caller can handle it, such as a missing project. By default, the first expected error stops the operation and becomes its result. This page explains how expected errors differ from exceptions and which functions change what happens after an error.

# Expected errors and exceptions

Return an expected error when the step knows what went wrong and the caller can act on it. The `Projects.GetById` step, for example, looks for a project and knows when there is none:

```csharp
public static partial class Projects
{
    [Step]
    public readonly partial record struct GetById(int Id)
    {
        private Result<Project> Execute(ProjectStore store)
            => store.Find(Id) is { } project
                ? Ok(project)
                : Error(new ProjectNotFound(Id));
    }
}
```

`ProjectNotFound` is an ordinary record that you define yourself to carry the ID of the missing project. If the database connection breaks, the step does not know whether the project exists. In that case, let the exception through instead of returning `ProjectNotFound`.

|                               | Expected error                       | Exception           |
| ----------------------------- | ------------------------------------ | ------------------- |
| How it starts                 | `return Error(...)`                  | `throw`             |
| How the caller gets it        | In the result, handled in a `switch` | As a .NET exception |
| Foam lists it for the caller  | Yes                                  | No                  |
| `OrElse`, `MapError`, `Retry` | Can act on it                        | Ignore it           |

# Functions for errors

You call `OrElse`, `MapError`, `Retry` and `Timeout` on a step. `Validate` takes the steps as arguments.

| You want to                         | Use                                         |
| ----------------------------------- | ------------------------------------------- |
| Run another step after an error     | [`OrElse`](./handling-errors.md#orelse)     |
| Give the caller a different error   | [`MapError`](./handling-errors.md#maperror) |
| Report several errors at once       | [`Validate`](./handling-errors.md#validate) |
| Try again, for example after a wait | [`Retry`](./retry.md)                       |
| Set a time limit for a step         | [`Timeout`](./timeout.md)                   |

An error that the operation does not handle goes to the caller, which handles it in a [`switch` on the result](../running-steps.md#run-a-step).

# When a step throws

When a step throws an exception, the operation stops and the exception normally reaches the code that called `ExecuteAsync`. No later step starts, and neither `OrElse`, `MapError` nor `Retry` reacts to the exception. [Cleanup](../resources/index.md) still runs, so resources such as locks and transactions can be released. If cleanup also throws, `ExecuteAsync` throws a `CleanupException` instead, which holds the original exception in its `BodyException` property.

## Turn an exception into an expected error

Some libraries throw a specific exception for a situation that your caller can handle. When that happens, catch the exception in the step that calls the library and return an expected error instead.

In this example, `Projects.Write.SaveName` saves a project under a new name and returns the saved project. If the name is already taken, the database throws a `DuplicateNameException`. Both `ProjectDatabase` and `DuplicateNameException` stand for types from your own library.

```csharp
public sealed record NameTaken(string Name);

public static partial class Projects
{
    public static partial class Write
    {
        [Step]
        public readonly partial record struct SaveName(
            Project Project, string Name)
        {
            private async ValueTask<Result<Project>> Execute(
                ProjectDatabase database, CancellationToken cancellationToken)
            {
                try
                {
                    return Ok(await database.RenameAsync(
                        Project.Id, Name, cancellationToken));
                }
                catch (DuplicateNameException)
                {
                    return Error(new NameTaken(Name));
                }
            }
        }
    }
}
```

Foam now lists `NameTaken` as a possible error of the step, so the code that calls `Projects.Write.SaveName` can handle it in a `switch` alongside the successful result:

```csharp
var message = await executor.ExecuteAsync(
    Projects.Write.SaveName(project, name), ct) switch
{
    Project saved => $"Renamed to {saved.Name}",
    NameTaken taken => $"{taken.Name} is already in use"
};
```

Catch only the exception you expect. Using `catch (Exception)` here would also turn bugs and cancellation into a `NameTaken` error.

# Cancellation

When a run is canceled, `ExecuteAsync` normally throws an `OperationCanceledException` instead of returning an expected error. If the last step is already running and ignores the cancellation token, however, the caller may still get its result.

`OrElse`, `MapError` and `Retry` do not handle cancellation as an expected error. If `Retry` is waiting before its next attempt, cancellation ends that wait immediately. Once Foam notices the cancellation, it stops starting new work, but cleanup still runs. [Cancel a run](../running-steps.md#cancel-a-run) explains how to cancel a run using the `CancellationToken` you pass to `ExecuteAsync`.
