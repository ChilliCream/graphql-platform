using Foam.TestingFixtures;

namespace Foam.Testing.Tests;

[Step]
internal sealed partial record JoinTitles([Requires<Writable>] Document First, [Requires<Writable>] Document Second)
{
    private string Execute() => $"{First.Title}, {Second.Title}";
}
