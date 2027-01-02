using static Foam.Flow;

namespace Foam.AotTests;

internal static partial class Values
{
    [Step]
    internal readonly partial record struct ReadValue(int Value)
    {
        private Result<int> Execute() => Ok(Value);
    }
}
