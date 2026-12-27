# Resources, transactions and nested scopes

Read [SKILL.md](SKILL.md) first. The blocks on this page form a project of their own. For the rules of a wrapper, see [wrappers](wrappers.md). For depth, see the guide on [resources](../resources/index.md).

| To | Write |
|---|---|
| Use a service from the service provider | A plain parameter of the leaf's `Execute` |
| Use a resource that a surrounding step opened | A `[Scoped]` parameter of the leaf's `Execute` |
| Hand a resource to every step inside `child` | `Provide(child, resource)`. `[Scoped]` finds it by its type. |
| Open a resource and release it on every exit | `Using(acquire, resource => body)`. It disposes the resource after success, error, exception and cancellation. `Using(acquire, resource => body, resource => release)` runs a release step instead. A resource that is neither `IDisposable` nor `IAsyncDisposable` needs that form ([FOAM504](../diagnostics/foam504.md)). To clean up after work that opens no resource, write `work.Finally(release)`. A release step returns no value and cannot fail ([FOAM503](../diagnostics/foam503.md)). |
| Make the build check that a step runs inside a transaction | `[Requires<TransactionScope>]` on the record, see [Require a scope](#require-a-scope) |

## Write a transaction once

`Using` owns the lifetime of a resource, and `Provide` makes it available. A transaction needs both. `Transaction<T>` below is a **wrapper**: a composition that receives the work as `IStep<T> Next`. An error in `Next` skips the commit, and `Using` still releases the session. Commit in the body with `Do`, because a commit can fail and a release step also runs after errors. `Session` stands for a database transaction. It works on a copy of the rows and writes them back on commit.

```csharp
// Transaction.cs
global using Foam;
global using static Foam.Flow;
global using static Orders.Steps;

namespace Orders;

public sealed record DuplicateRow(string Row);
public sealed record Database(HashSet<string> Rows);
public sealed record Tenant(string Name);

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

public sealed class TransactionScope
{
    private TransactionScope() { }
    public static TransactionScope Instance { get; } = new();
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
    private IStep<T> Execute()
        => Using(Begin(), session => Provide(Provide(Next, session), TransactionScope.Instance).Do(Commit(session)));
}

[Step]
public readonly partial record struct InsertRow(string Row)
{
    private Result<Unit> Execute([Scoped] Session session) => session.Rows.Add(Row) ? Ok() : Error(new DuplicateRow(Row));
}

[Step, Requires<TransactionScope>]
public sealed partial record InsertOrder(string Order, string Line)
{
    private IStep<Unit> Execute() => InsertRow(Order).Then(InsertRow(Line));
}
```

- Run `Next` exactly once on each successful path. Its errors pass through the wrapper. `ExecuteAsync(Transaction(work))` returns them as an untyped `Failure` in the plain `Result<T>`, see [wrappers](wrappers.md). To handle an error by its type, call the wrapper inside a composition, such as `AddOrderWithGift` below.
- A composition that opens no scope passes a `[Scoped]` parameter on to its caller, so the use case decides what one transaction covers. Run without that scope, the step throws [FOAM905](../diagnostics/foam905.md).

## Require a scope

`InsertOrder` writes two rows that belong together. `[Requires<TransactionScope>]` makes the build report each call outside of a `Provide` of a `TransactionScope` ([FOAM501](../diagnostics/foam501.md)). The type only names the scope, so all runs share one instance.

- **The build checks that a `Provide` encloses the call, not that a transaction is open.** `Transaction` must begin and commit it. Provide the instance nowhere else.
- **Only the build makes this check.** A step that must also fail at run time takes `[Scoped] TransactionScope` in its `Execute`.
- **A step in between must declare the requirement too**, when it calls `InsertOrder` without opening the transaction. The scope type must be public if steps in other projects require it.

## Nest scopes

- **The nearest `Provide` of a type wins, and the outer value is back after it.** `ReadTenants` below prints `outer, inner, outer`. **Nested `Using` releases the inner resource first.**
- **A `Transaction` inside a `Transaction` is independent.** The inner one commits on its own, and its rows stay when the outer one fails. Put [work that follows the commit](../resources/after-commit.md) after the outermost `Transaction`.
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

[Step]
public sealed partial record InTenant(IStep<string> Next, string Name)
{
    private IStep<string> Execute() => Provide(Next, new Tenant(Name));
}

[Step]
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

var database = new Database([]);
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

// Wrong: FOAM501. InsertOrder needs the scope: Transaction(InsertOrder(Order, Line)).
[Step]
public sealed partial record AddOrder(string Order, string Line)
{
    private IStep<Unit> Execute() => InsertOrder(Order, Line);
}

// Wrong: FOAM502. A Mocha message starts without a scope: Transaction(InsertRow(Row)).
[Step]
public sealed partial record SendRow(string Row) : Mocha.Mediator.ICommand<SendRow.Result>
{
    private IStep<Unit> Execute() => InsertRow(Row);
}

// Wrong: FOAM512. Both branches use one session. To save both rows or neither, return IStep<Unit>: Transaction(InsertRow(A).Then(InsertRow(B))).
// Only if one row may commit when the other fails, open one transaction per branch: WhenAll(Transaction(InsertRow(A)), Transaction(InsertRow(B))).
[Step]
public sealed partial record AddBoth(string A, string B)
{
    private IStep<(Unit, Unit)> Execute() => Transaction(WhenAll(InsertRow(A), InsertRow(B)));
}
```
