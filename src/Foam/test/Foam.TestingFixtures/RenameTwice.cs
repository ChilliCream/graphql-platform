namespace Foam.TestingFixtures;

[Step]
public sealed partial record RenameTwice([Requires<Writable>, Requires<Active>] Document Document, string Title)
{
    private IStep<Document> Execute()
        => from first in new Rename(Document, "Draft")
           from second in new Rename(Document, Title)
           select second;
}
