namespace Foam.TestingFixtures;

public static partial class Conditions
{
    [Step]
    public sealed partial record Guard<T>(IStep<T> Next, [Requires<Writable>] Document Document)
    {
        private IStep<T> Execute() => Next;
    }
}
