using Foam.TestingFixtures;

namespace Foam.Testing.Tests;

[Step]
internal sealed partial record PublishRenamed([Requires<Writable>, Requires<Active>] Document Document, string Title)
{
    private IStep<string> Execute() => new Rename(Document, Title).Then(_ => new PublishDocument(Document));
}
