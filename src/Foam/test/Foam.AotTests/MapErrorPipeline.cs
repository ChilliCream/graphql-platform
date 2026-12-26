using Foam.Testing;
using static Foam.AotTests.Steps;
using static Foam.Flow;

namespace Foam.AotTests;

[Step]
internal sealed partial record MapErrorPipeline(object Selected)
{
    private IStep<int> Execute() => RejectValue().MapError(_ => Selected);
}

internal static class MapErrorMarkerProbe
{
    public static async Task VerifyAsync()
    {
        var plan = MapErrorPipeline.Plan;
        if (!plan.Root.HasCompiledMethod)
        {
            throw ThrowHelper.Unexpected("MapError compiled method", true, false);
        }

        var walked = plan.WithoutCompiledMethods();
        var executor = new StepExecutor();
        foreach (var selected in new object[] { Ok("wrong result type"), new MarkerOnly() })
        {
            var request = MapErrorPipeline(selected);
            var fluent = RejectValue().MapError(_ => selected);
            await Reject(() => executor.ExecuteAsync(fluent));
            await Reject(() => StepRuntime.Default.ExecuteAsync(plan, request, default));
            await Reject(() => StepRuntime.Default.ExecuteAsync(walked, request, default));
        }

        Console.WriteLine("MapError: fluent, compiled and walked paths rejected wrong-result and marker-only steps");
    }

    private static async Task Reject(Func<ValueTask<Result<int>>> run)
    {
        try
        {
            await run();
        }
        catch (InvalidOperationException error) when (Equals(error.Data["foam.code"], "FOAM925"))
        {
            return;
        }

        throw ThrowHelper.Unexpected("MapError step result", "FOAM925", "no exception");
    }

    private sealed class MarkerOnly : IStep;
}
