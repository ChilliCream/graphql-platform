using Mocha.Mediator;

namespace Foam.Mocha.Tests;

internal static partial class GroupedQueries
{
    [Step]
    internal sealed partial record ReadCount(int Count) : IQuery<int>
    {
        private int Execute() => Count + 1;
    }
}
