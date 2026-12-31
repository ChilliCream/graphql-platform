using Foam.TestingFixtures;

namespace Foam.Testing.Tests;

internal static partial class GroupedDocuments
{
    internal partial record Edits
    {
        [Step]
        internal readonly partial record struct ReadTitle([Requires<Writable>] Document Document)
        {
            private string Execute() => Document.Title;
        }
    }
}
