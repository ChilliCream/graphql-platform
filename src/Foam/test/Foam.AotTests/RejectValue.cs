using static Foam.Flow;

namespace Foam.AotTests;

internal static partial class Values
{
    [Step]
    internal readonly partial record struct RejectValue
    {
        private Result<int> Execute() => Error(new Missing());
    }
}
