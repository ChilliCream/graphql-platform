using Foam.TestingFixtures;

namespace Foam.Testing.Tests;

[Step]
internal sealed partial record WhileWritable<T>(IStep<T> Next, [Requires<Writable>] Document Document)
{
    private IStep<T> Execute() => Next;
}
