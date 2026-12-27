namespace Foam.TestingFixtures;

[Step]
internal sealed partial record Archive([Requires<Writable>] Document Document)
{
    private int Execute() => Document.Id;
}
