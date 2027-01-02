# Move existing code to steps

Read [SKILL.md](SKILL.md) first. Use this page when the logic sits in controllers, endpoints, resolvers, message handlers, services or workers, in one style or in several. Keep entry points thin. Run one step per use case and let the model enforce its own rules.

Keep what a client can see: routes, status codes, response bodies, messages and who may do what. When two entry points do the same thing differently, keep both answers at the edge, use one use case behind them, and report the difference. Keep existing controllers, Minimal API routes and resolvers. Switching frameworks can change validation and error responses.

## 1. List what the application does

Read every entry point and write one line for each: the use case, the records it gets, who may do it, the change, its effects (an email, a payment), and every answer it can give. Mark entry points that do the same thing.

Done when every route, field, message and worker is on the list, and every condition in the old code belongs to one line.

## 2. Agree on the words

Choose one name for each lookup, access check, change and error. Use the [naming table](SKILL.md#name-things) across entities: `Loans.GetById` and `Members.GetById` return the record or their own error. Use `Find` when the lookup may return `null`. Use folders for entities. Keep operations and groups in one namespace such as `Library`, not `Loans`, which would hide the group.

Done when every condition has [one home](SKILL.md#decide-what-is-a-step) and no two names mean the same thing.

## 3. Give the model its rules

A rule about a valid change moves from the controller or handler to a method of the model, and the setters that would go around it become private. Keep Foam out of the model. Return a rejection as a union, so that the change step can list the errors. A record without rules stays a plain record: do not invent methods for it.

```csharp
// Loan.cs
global using Foam;
global using static Foam.Flow;

namespace Library;

public sealed record LoanReturned(int Id);
public sealed record ExtensionLimitReached(int Id);
public union ExtendResult(Loan, LoanReturned, ExtensionLimitReached);

public sealed class Loan(int id, string member, DateOnly dueOn)
{
    public int Id { get; } = id;
    public string Member { get; } = member;
    public DateOnly DueOn { get; private set; } = dueOn;
    public int Extensions { get; private set; }
    public bool IsReturned { get; private set; }

    internal ExtendResult Extend(int days)
    {
        if (IsReturned)
        {
            return new LoanReturned(Id);
        }

        if (Extensions == 2)
        {
            return new ExtensionLimitReached(Id);
        }

        DueOn = DueOn.AddDays(days);
        Extensions++;
        return this;
    }
}
```

- **Turn a method that throws a rejection into one that returns it**, and remove the obsolete catches and exception once all callers handle the result. Catch only expected exceptions from code you cannot change.
- **Map a union with a `switch` expression.** The compiler does not check that a `switch` statement covers every case. When an input has the name of its type, write `Loan _ => Ok()`, because `Loan => Ok()` means the input.
- **Declare a rejection next to the model or the step that returns it**, not in one file for all.
- **A condition that several queries share is written once**, as a static `Expression` on the model: `Where(Loan.IsOpen)`. Put the rule for acting on someone else’s behalf in one method on the caller.
- **Make a member that you add or change `internal` when the type is part of an API.** Check the schema and serialized output. Even changing a public method from `void` to a value can expose a new field.

## 4. Write the use cases

Use a [private method](composition.md#private-methods) for a calculation that can fail (`Result<T>`) or a sequence of steps (`IStep<T>`). If only this operation needs a lookup that calls a service, declare a private `[Step]` inside it and use `new`. Move shared work to a `[Step]` in the group.

Keep the operation and its changes in the entity folder. The remaining blocks complete the `Library` project above. `Extend` has two rules and is one step, because it is one change:

```csharp
// ExtendLoan.cs
namespace Library;

[Step]
public sealed partial record ExtendLoan(Caller Caller, int Id, int Days)
{
    private IStep<Loan> Execute()
        => from loan in Loans.GetById(Id)
           where Loans.CanWrite(Caller, loan)
           from extended in Loans.Write.Extend(loan, Days)
           from _ in Loans.Write.SaveChanges()
           select extended;
}

public static partial class Loans
{
    public static partial class Write
    {
        [Step]
        public readonly partial record struct Extend([Requires<Writable>] Loan Loan, int Days)
        {
            private Result<Loan> Execute()
                => Loan.Extend(Days) switch
                {
                    Loan loan => Ok(loan),
                    LoanReturned returned => Error(returned),
                    ExtensionLimitReached reached => Error(reached)
                };
        }

        [Step]
        public readonly partial record struct SaveChanges
        {
            private Task Execute(LoanStore store, CancellationToken ct) => store.SaveAsync(ct);
        }
    }
}
```

```csharp
// Loans.cs
namespace Library;

public sealed record Caller(string Name, bool IsStaff);
public sealed record LoanNotFound(int Id);

public sealed class LoanStore
{
    private readonly Dictionary<int, Loan> _loans = new() { [1] = new(1, "Ann", new DateOnly(2030, 1, 1)) };
    public Loan? Find(int id) => _loans.GetValueOrDefault(id);
    public Task SaveAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

public static partial class Loans
{
    private sealed class Writable;

    [Step]
    public readonly partial record struct GetById(int Id)
    {
        private Result<Loan> Execute(LoanStore store)
            => store.Find(Id) is { } loan ? Ok(loan) : Error(new LoanNotFound(Id));
    }

    [Step]
    public sealed partial record CanWrite(Caller Caller, [Ensures<Writable>] Loan Loan)
    {
        private static bool MayExtend(Caller caller, [Proves<Writable>] Loan loan)
            => caller.IsStaff || caller.Name == loan.Member;

        private IStep<Unit> Execute()
            => MayExtend(Caller, Loan) ? Ok() : Error(new LoanNotFound(Loan.Id));
    }
}
```

- **Keep the access check separate from the lookup.** Here a member asking for someone else’s loan gets the same answer as for a missing loan. When a role or an ID decides access before the read, check that input first, even for a query. Require the proof on the same input wherever a step depends on it.
- **Before an irreversible effect**, such as charging a card, check the same model rule that the change uses. If several reasons can prevent payment, let one model method return them and a `CheckPayable` step map them to errors.
- **An update without loading**, such as `ExecuteUpdateAsync`, is one change step: it asks the model whether the value is valid, then updates.
- **Preserve which error the caller gets first.** If the old code checked permission, validated a field, then looked up the record, keep those steps in that order in the operation. Checking the field only at the entry point can hide a permission error. Checking it only in the model’s change method can let a missing record hide the field error.
- **Preserve the order of effects and existing transactions.** For a new flow, charge, save, then send the email. Save once if possible. When a read and change must be atomic, or two saves must succeed together, use a [transaction wrapper](resources.md). Send the email after commit.
- **A value that must be unique** is checked in the change step, for a clear answer, and by a unique index, for two requests at once. When the old code answered that race with a fault, keep it and report it.

## 5. Make the entry points thin

An entry point reads its input, runs one step and maps each case of the result. All entry points of one kind map errors in the same way. A field that only one entry point requires is input of that entry point, so it is checked there.

```csharp
// LoanEndpoint.cs
namespace Library;

public sealed class LoanEndpoint(IStepExecutor executor)
{
    public async Task<(int Status, object? Body)> ExtendAsync(Caller caller, int id, int days, CancellationToken cancellationToken)
        => await executor.ExecuteAsync(new ExtendLoan(caller, id, days), cancellationToken) switch
        {
            Loan loan => (200, loan),
            LoanNotFound => (404, null),
            LoanReturned or ExtensionLimitReached => (409, null)
        };
}
```

## 6. Remove the old code and read the result

Delete the services, handlers, repositories and exceptions that nothing uses any more. Remove a mediator that only forwards the call, but keep it if its pipeline performs work. See [Mocha](mocha.md) for messages that are steps. Then read all use cases one after the other, as a reviewer who has never seen them.

Done when all of this is true:

- The build has no errors and no new warnings, and every line of the list from step 1 has its use case.
- Every write reads as load, check, change, return, and similar use cases have the same shape and the same words.
- Each condition is written once. No entry point contains a rule of the model or a query. No step only wraps a calculation or another step, none repeats a rule of the model, and none catches an exception of your own model.
- Every restricted change requires proof of access. Tests cover success and every rejection, including their status codes, messages and side effects.
