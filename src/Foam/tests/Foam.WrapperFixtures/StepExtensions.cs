namespace Foam.WrapperFixtures;

public static class StepExtensions
{
    [StepFactory]
    public static DefaultChild DefaultChild(this IStep<int> child, int tag = 7) => new(child, tag);
}
