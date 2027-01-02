using Foam.TestingFixtures;
using static Foam.Flow;

namespace Foam.Testing.Tests;

[Step]
internal readonly partial record struct PublishDocument([Requires<Writable>, Requires<Active>] Document Document)
{
    private Result<string> Execute() => Document.Id >= 0 ? Ok(Document.Title) : Error(new Missing(Document.Id));
}
