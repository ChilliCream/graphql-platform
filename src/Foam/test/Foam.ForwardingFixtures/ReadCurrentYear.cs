namespace Foam.ForwardingFixtures;

[Step]
public readonly partial record struct ReadCurrentYear
{
    private int Execute(TimeProvider timeProvider) => timeProvider.GetUtcNow().Year;
}
