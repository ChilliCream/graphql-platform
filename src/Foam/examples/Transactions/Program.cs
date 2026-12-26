using Foam;
using Transactions;
using static Transactions.Steps;

var store = new ProjectStore();
var executor = new StepExecutor(store);

await EnsureAsync(1, "Keep original");
store.BusyAttempts = 1;
await EnsureAsync(2, "New");
await EnsureAsync(3, "");
store.RejectCommit = true;
await EnsureAsync(4, "Uncommitted");
Console.WriteLine($"Project 4 persisted: {store.Find(4) is not null}");

async Task EnsureAsync(int id, string name)
{
    store.Trace.Clear();
    var outcome = await executor.ExecuteAsync(EnsureProject(id, name)) switch
    {
        Project project => project.Name,
        InvalidName => "invalid name",
        StoreBusy => "store busy",
        CommitFailed => "commit failed"
    };

    Console.WriteLine($"{id}: {outcome} ({string.Join(", ", store.Trace)})");
}
