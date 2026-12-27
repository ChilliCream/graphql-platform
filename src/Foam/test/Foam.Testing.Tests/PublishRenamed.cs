using Foam.TestingFixtures;
using static Foam.Testing.Tests.Steps;
using static Foam.TestingFixtures.Steps;

namespace Foam.Testing.Tests;

[Step]
internal sealed partial record PublishRenamed([Requires<Writable>, Requires<Active>] Document Document, string Title)
{
    private IStep<string> Execute() => Rename(Document, Title).Then(_ => PublishDocument(Document));
}
