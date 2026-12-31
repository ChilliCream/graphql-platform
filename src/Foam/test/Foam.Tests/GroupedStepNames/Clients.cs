namespace Foam.Tests.GroupedStepNames;

internal static partial class Clients
{
    internal static partial class Write
    {
        [Step]
        internal sealed partial record Delete
        {
            private int Execute() => 1;

            internal sealed record Error;
        }
    }
}
