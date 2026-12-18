namespace Mocha.TestHelpers;

public static class KnownDefect
{
    public static async Task ExpectAsync<TSymptom>(string finding, Func<Task> correctBehavior)
        where TSymptom : Exception
    {
        try
        {
            await correctBehavior().ConfigureAwait(false);
        }
        catch (TSymptom)
        {
            return;
        }

        throw new KnownDefectResolvedException(finding);
    }
}

public sealed class KnownDefectResolvedException(string finding)
    : Exception(
        $"{finding} no longer reproduces. "
        + "Remove the KnownDefect wrapper so that this test guards the fix.");
