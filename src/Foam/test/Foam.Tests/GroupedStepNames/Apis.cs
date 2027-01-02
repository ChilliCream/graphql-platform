namespace Foam.Tests.GroupedStepNames;

internal static partial class Apis
{
    internal static partial class Write
    {
        [Step]
        internal sealed partial record Delete
        {
            private int Execute() => 2;

            internal sealed record Error;
        }
    }
}
