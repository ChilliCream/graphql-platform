# Resources, transactions and nested scopes

Read [SKILL.md](SKILL.md) first. The blocks on this page form a project of their own. For the rules of a wrapper, see [wrappers](wrappers.md). For depth, see the guide on [resources](../resources.md).

| To | Write |
|---|---|
| Use a service from the service provider | A plain parameter of the leaf's `Execute` |
| Use a resource that a surrounding step opened | A `[Scoped]` parameter of the leaf's `Execute` |
| Hand a resource to every step inside `child` | `Provide(child, resource)`. `[Scoped]` finds it by its type. |
| Open a resource and release it on every exit | `Using(acquire, resource => body)`. It disposes the resource, which is `IDisposable` or `IAsyncDisposable`, after success, error, exception and cancellation. `Using(acquire, resource => body, resource => release)` runs a release step instead of disposing. To clean up after work that opens no resource, write `work.Finally(release)`. A release step returns no value and cannot fail. |

## Write a transaction once

`Using` owns the lifetime of a resource, and `Provide` makes it available. A transaction needs both. `Transaction<T>` below is a **wrapper**: a composition that receives the work as `IStep<T> Next`. An error in `Next` skips the commit, and `Using` still releases the session. `Session` stands for a database transaction. It works on a copy of the rows and writes them back on commit.

```csharp
// Transaction.cs
global using Foam;
global using static Foam.Flow;
global using static Orders.Steps;

namespace Orders;

public sealed record DuplicateRow(string Row);

public sealed class Database
{
    public HashSet<string> Rows { get; } = [];
}

public sealed class Session(string name, HashSet<string> target) : IDisposable
{
    public HashSet<string> Rows { get; } = [.. target];

    public void Commit()
    {
        Console.WriteLine($"commit {name}");
        target.UnionWith(Rows);
    }

    public void Dispose() => Console.WriteLine($"release {name}");
}

[Step]
public readonly partial record struct Begin
{
    private Session Execute(Database database) => new("transaction", database.Rows);
}

[Step]
public readonly partial record struct Commit(Session Session)
{
    private void Execute() => Session.Commit();
}

[Step]
public sealed partial record Transaction<T>(IStep<T> Next)
{
    private IStep<T> Execute() => Using(Begin(), session => Provide(Next, session).Do(Commit(session)));
}

[Step]
public readonly partial record struct InsertRow(string Row)
{
    private Result<Unit> Execute([Scoped] Session session) => session.Rows.Add(Row) ? Ok() : Error(new DuplicateRow(Row));
}
```

- The leaf asks for the session, and the use case decides what one transaction covers. `Transaction(InsertRow("order").Then(InsertRow("line")))` saves both rows or neither.
- Run `Next` exactly once on each successful path. Its errors pass through the wrapper. Call the wrapper inside a named composition such as `AddOrderWithGift` below, handle the errors there, and run that composition. `ExecuteAsync(Transaction(work))` can throw an `InvalidOperationException` when `work` returns an error.
- A composition that opens no scope passes the requirement on to its caller, and then works inside any transaction. Run without that scope, the step throws [FOAM905](../diagnostics/FOAM905.md).
- Commit in the body with `Do`, because a commit can fail. A release step also runs after errors and must not fail.

## Nest scopes

- **The nearest `Provide` of a type wins, and the outer value is back after it.** `ReadTenants` below prints `outer, inner, outer`. **Nested `Using` releases the inner resource first.**
- **A `Transaction` inside a `Transaction` is independent.** The inner one commits on its own, and its rows stay when the outer one fails.
- **To join the outer transaction, read its session.** `BeginSavepoint` takes it as a nullable `[Scoped]` parameter, which is `null` when no scope provides one. An error undoes only the work inside the savepoint, and the outer commit saves the rest.

```csharp
// Nested.cs
namespace Orders;

[Step]
public readonly partial record struct BeginSavepoint
{
    private Session Execute(Database database, [Scoped] Session? outer) => new("savepoint", outer?.Rows ?? database.Rows);
}

[Step]
public sealed partial record Savepoint<T>(IStep<T> Next)
{
    private IStep<T> Execute() => Using(BeginSavepoint(), session => Provide(Next, session).Do(Commit(session)));
}

[Step]
public sealed partial record AddOrderWithGift(string Order, string Gift)
{
    private IStep<Unit> Execute()
        => Transaction(
            InsertRow(Order)
                .Then(Savepoint(InsertRow(Gift)).OrElse(error => error switch { DuplicateRow => Ok(), _ => error })));
}

public sealed record Tenant(string Name);

[Step]
public sealed partial record InTenant(IStep<string> Next, string Name)
{
    private IStep<string> Execute() => Provide(Next, new Tenant(Name));
}

// [Pre<InTenant>] on the record makes the build report a call outside of the wrapper InTenant.
[Step, Pre<InTenant>]
public readonly partial record struct GetTenantName
{
    private string Execute([Scoped] Tenant tenant) => tenant.Name;
}

[Step]
public sealed partial record ReadTenants
{
    private IStep<string> Execute()
        => InTenant(
            from before in GetTenantName()
            from nested in InTenant(GetTenantName(), "inner")
            from after in GetTenantName()
            select $"{before}, {nested}, {after}",
            "outer");
}
```

```csharp
// Program.cs
using Microsoft.Extensions.DependencyInjection;
using Orders;

var database = new Database();
await using var services = new ServiceCollection().AddSingleton(database).BuildServiceProvider();
var executor = new StepExecutor(services);
Console.WriteLine((await executor.ExecuteAsync(ReadTenants())).Value);
await executor.ExecuteAsync(AddOrderWithGift("order 1", "gift"));
await executor.ExecuteAsync(AddOrderWithGift("order 2", "gift"));
Console.WriteLine($"{database.Rows.Count} rows");
```

```text
outer, inner, outer
commit savepoint
release savepoint
commit transaction
release transaction
release savepoint
commit transaction
release transaction
3 rows
```

## Fix what the build reports

```csharp
// Wrong.cs
namespace Orders;

// Wrong: FOAM501. GetTenantName needs the wrapper: InTenant(GetTenantName(), "name").
[Step]
public sealed partial record ReadNoTenant
{
    private IStep<string> Execute() => GetTenantName();
}

// Wrong: FOAM502. A Mocha message starts without a scope: Transaction(InsertRow(Row)).
[Step]
public sealed partial record SendRow(string Row) : Mocha.Mediator.ICommand<SendRow.Result>
{
    private IStep<Unit> Execute() => InsertRow(Row);
}

// Wrong: FOAM503. InsertRow can fail, so it is not a release step. Run it in the body.
[Step]
public sealed partial record AddLast(string Row, string Last)
{
    private IStep<Unit> Execute() => Transaction(InsertRow(Row).Finally(InsertRow(Last)));
}

// Wrong: FOAM504. A List is not disposable. Pass a release step: Using(..., rows => ..., rows => Clear(rows)).
[Step]
public sealed partial record CountRows
{
    private IStep<int> Execute() => Using(Ok(new List<string>()), rows => Ok(rows.Count));
}

// Wrong: FOAM512. Both branches use one session. To save both rows or neither, return IStep<Unit>: Transaction(InsertRow(A).Then(InsertRow(B))).
// Only if one row may commit when the other fails, open one transaction per branch: WhenAll(Transaction(InsertRow(A)), Transaction(InsertRow(B))).
[Step]
public sealed partial record AddBoth(string A, string B)
{
    private IStep<(Unit, Unit)> Execute() => Transaction(WhenAll(InsertRow(A), InsertRow(B)));
}
```
