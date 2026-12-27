namespace Foam.TestingFixtures;

[Step]
public sealed partial record Guard<T>(IStep<T> Next, [Requires<Writable>] Document Document)
{
    private IStep<T> Execute() => Next;
}
