using Mocha.Mediator;
using static Foam.Flow;

namespace Foam.Mocha.Tests;

[Step]
internal sealed partial record SaveItem(SaveItem.Outcome Completion) : ICommand<SaveItem.Result>
{
    internal const string ExceptionMessage = "The command threw after saving.";

    private async Task<Result<int>> Execute(TransactionDbContext db, CancellationToken cancellationToken)
    {
        var id = await db.SaveItemAsync(cancellationToken);
        if (Completion == Outcome.Throw)
        {
            throw new InvalidOperationException(ExceptionMessage);
        }

        return Completion == Outcome.Reject ? Error(new Rejected(id)) : Ok(id);
    }

    public enum Outcome
    {
        Succeed,
        Reject,
        Throw
    }

    public sealed record Rejected(int Id);
}
