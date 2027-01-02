using static Foam.Flow;

namespace Foam.TestingFixtures;

[Step]
public readonly partial record struct Rename([Requires<Writable>, Requires<Active>] Document Document, string Title)
{
    private Result<Document> Execute()
        => Title == "Taken" ? Error(new TitleTaken(Title)) : Ok(Document with { Title = Title });
}
