using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using static Foam.Flow;

namespace Foam.AotTests;

[Step]
internal readonly partial record struct Twice(int Value)
{
    private Result<int> Execute() => Ok(Value * 2);
}

[Step]
internal sealed partial record AddOne(IStep<int> Source)
{
    private IStep<int> Execute() => Source.Map(static value => value + 1);
}

// ReadValue runs below this composition and Constant, ReadLater suspends, and Twice is a step input.
[Step]
internal sealed partial record ObservedPipeline(int Value, Task Resume)
{
    private IStep<int> Execute()
        => from first in new Constant(Value)
           from second in Values.ReadLater(first + 1, Resume)
           from third in new AddOne(new Twice(second))
           select third;
}

internal static class ListenerProbe
{
    public static async Task VerifyAsync()
    {
        var calls = new List<string>();
        var services = new ServiceCollection();
        services.AddSingleton(calls);
        services.AddFoam().AddDiagnosticEventListener<CallListener>().AddInstrumentation();
        var spans = new List<string>();
        using var activities = new ActivityListener
        {
            ShouldListenTo = static source => source.Name == "ChilliCream.Foam",
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) =>
                ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = span => spans.Add($"{span.GetTagItem("foam.step.type")}")
        };
        ActivitySource.AddActivityListener(activities);
        var measured = new List<string>();
        using var durations = new MeterListener
        {
            InstrumentPublished = static (instrument, listener) =>
            {
                if (instrument is { Name: "foam.step.duration", Meter.Name: "ChilliCream.Foam" })
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            }
        };
        durations.SetMeasurementEventCallback<double>((_, _, tags, _) => measured.Add($"{tags[0].Value}"));
        durations.Start();
        await using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using var scope = provider.CreateAsyncScope();
        var executor = scope.ServiceProvider.GetRequiredService<IStepExecutor>();
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var pending = executor.ExecuteAsync(new ObservedPipeline(3, resume.Task));
        Check(
            "Calls before release",
            "start Values.ReadValue, end Values.ReadValue, start Values.ReadLater",
            string.Join(", ", calls));
        resume.SetResult();
        var result = await pending;

        Check("Observed result", 9, result.Value);
        var observed = string.Join(", ", calls);
        Check(
            "Calls",
            "start Values.ReadValue, end Values.ReadValue, start Values.ReadLater, end Values.ReadLater, start Twice, end Twice",
            observed);
        Console.WriteLine($"Listener: {observed}");
        var traced = string.Join(", ", spans);
        Check("Spans", "Foam.AotTests.Values.ReadLater, Foam.AotTests.AddOne, Foam.AotTests.ObservedPipeline", traced);
        Console.WriteLine($"Spans: {traced}");
        var recorded = string.Join(", ", measured);
        Check("Durations", traced, recorded);
        Console.WriteLine($"Durations: {recorded}");
    }

    private static void Check<TValue>(string scenario, TValue expected, TValue actual) where TValue : notnull
    {
        if (!EqualityComparer<TValue>.Default.Equals(expected, actual))
        {
            throw ThrowHelper.Unexpected(scenario, expected, actual);
        }
    }

    private sealed class CallListener(List<string> calls) : StepListener
    {
        public override bool CanHandle(StepInfo step)
            => step.Type == typeof(Values.ReadValue)
            || step.Type == typeof(Values.ReadLater)
            || step.Type == typeof(Twice);

        public override IDisposable Execute(StepInfo step)
        {
            calls.Add("start " + step.Name);
            return new Scope(calls, step.Name);
        }

        private sealed class Scope(List<string> calls, string name) : IDisposable
        {
            public void Dispose() => calls.Add("end " + name);
        }
    }
}
