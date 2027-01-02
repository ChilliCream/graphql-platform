namespace Foam.TestingFixtures;

public static partial class Conditions
{
    [Step]
    public readonly partial record struct Echo<T>([Requires<Writable>] T Value)
    {
        private T Execute() => Value;
    }
}
