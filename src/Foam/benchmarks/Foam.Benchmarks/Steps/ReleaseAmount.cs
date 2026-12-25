using static Foam.Flow;

namespace Foam.Benchmarks;

[Step]
internal readonly partial record struct ReleaseAmount(int Amount, Action<int> Release)
{
    private Result<Unit> Execute()
    {
        Release(Amount);
        return Ok();
    }
}
