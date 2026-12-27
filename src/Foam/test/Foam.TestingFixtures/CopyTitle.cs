namespace Foam.TestingFixtures;

[Step]
public sealed partial record CopyTitle([Requires<Writable>] Document Source, [Requires<Writable>] Document Target)
{
    private Document Execute() => Target with { Title = Source.Title };
}
