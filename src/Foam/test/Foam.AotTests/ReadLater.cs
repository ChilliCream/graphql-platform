using static Foam.Flow;

namespace Foam.AotTests;

internal static partial class Values
{
    [Step]
    internal sealed partial record ReadLater(int Value, Task Resume)
    {
        private async ValueTask<Result<int>> Execute()
        {
            await Resume.ConfigureAwait(false);
            return Ok(Value);
        }
    }
}
