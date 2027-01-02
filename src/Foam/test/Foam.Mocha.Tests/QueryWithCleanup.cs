using static Foam.Flow;
using M = global::Mocha.Mediator;

namespace Foam.Mocha.Tests;

[Step]
internal sealed partial record QueryWithCleanup : M.IQuery<int>
{
    private IStep<int> Execute() => new Version().Finally(new ReleaseQuery());
}

[Step]
internal sealed partial record ReleaseQuery
{
    private Result<Unit> Execute(Action release)
    {
        release();
        return Ok();
    }
}
