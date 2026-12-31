using static Foam.Flow;
using static Foam.Tests.WrapperResults.WrapperStepsExtensions;

namespace Foam.Tests.WrapperResults;

internal sealed record DuplicateRow(string Row);

internal sealed record NameMissing(int Id);

internal sealed record BlankName;

internal sealed record Translated;

internal sealed record Tenant(string Name);

internal sealed class Journal : IServiceProvider
{
    public List<string> Entries { get; } = [];

    public object? GetService(Type type) => type == typeof(Journal) ? this : null;
}

internal sealed class Session(Journal journal) : IDisposable
{
    public void Write(string entry) => journal.Entries.Add(entry);

    public void Dispose() => journal.Entries.Add("release");
}

internal static partial class WrapperSteps
{
    [Step]
    internal readonly partial record struct OpenSession
    {
        private Session Execute(Journal journal) => new(journal);
    }

    [Step]
    internal readonly partial record struct CommitSession(Session Session)
    {
        private void Execute() => Session.Write("commit");
    }

    // A generic wrapper without an error of its own.
    [Step]
    internal sealed partial record Transaction<T>(IStep<T> Next)
    {
        private IStep<T> Execute()
            => Using(OpenSession(), session => Provide(Next, session).Do(CommitSession(session)));
    }

    [Step]
    internal readonly partial record struct CheckName(string Name)
    {
        private Result<Unit> Execute() => Name.Length != 0 ? Ok() : Error(new BlankName());
    }

    // A generic wrapper with an error of its own.
    [Step]
    internal sealed partial record NamedTransaction<T>(IStep<T> Next, string Name)
    {
        private IStep<T> Execute() => CheckName(Name).Then(Transaction(Next));
    }

    // A non-generic wrapper without an error of its own.
    [Step]
    internal sealed partial record InTenant(IStep<string> Next, string Name)
    {
        private IStep<string> Execute() => Provide(Next, new Tenant(Name));
    }

    // A non-generic wrapper with an error of its own.
    [Step]
    internal sealed partial record InNamedTenant(IStep<string> Next, string Name)
    {
        private IStep<string> Execute() => CheckName(Name).Then(Provide(Next, new Tenant(Name)));
    }

    [Step]
    internal readonly partial record struct InsertRow(string Row)
    {
        private Result<Unit> Execute([Scoped] Session session)
        {
            session.Write($"insert {Row}");
            return Row == "taken" ? Error(new DuplicateRow(Row)) : Ok();
        }
    }

    [Step]
    internal readonly partial record struct FindName(int Id)
    {
        private Result<string> Execute() => Id == 1 ? Ok("Ada") : Error(new NameMissing(Id));
    }
}

[Step]
internal readonly partial record struct FindNameLater(int Id)
{
    private async Task<Result<string>> Execute()
    {
        await Task.Yield();
        return Id == 1 ? Ok("Ada") : Error(new NameMissing(Id));
    }
}

[Step]
internal readonly partial record struct WaitForever
{
    private async Task Execute(CancellationToken cancellationToken)
        => await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
}

internal sealed class RemoteName : IStep<string>
{
    private static readonly Plan<RemoteName, string> s_plan = new(
        PlanNode.LeafAsync<RemoteName, string>(
            static (ref step, context) => step.Execute(context),
            CallContract.Empty,
            []));

    IPlan<string> IStep<string>.Plan => s_plan;

    private ValueTask<Result<string>> Execute(StepContext context) => new(Error(new NameMissing(2)));
}

// A child whose own typed result has a Failure case.
[Step]
internal sealed partial record FindRemoteName
{
    private IStep<string> Execute() => new RemoteName();
}

// Compositions around the wrappers. They know every error, so their results have no Failure case.
[Step]
internal sealed partial record AddRow(string Row)
{
    private IStep<Unit> Execute() => Transaction(InsertRow(Row));
}

[Step]
internal sealed partial record FindNameInTenant(int Id, string Name)
{
    private IStep<string> Execute() => InNamedTenant(FindName(Id), Name);
}
