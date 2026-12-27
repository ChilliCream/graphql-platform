using static Foam.TestingFixtures.Steps;

namespace Foam.TestingFixtures;

[Step]
public sealed partial record RenameTwice([Requires<Writable>, Requires<Active>] Document Document, string Title)
{
    private IStep<Document> Execute()
        => from first in Rename(Document, "Draft")
           from second in Rename(Document, Title)
           select second;
}
