using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Foam;

// The scope of one run whose duration is recorded. The runtime hands it the error of the run: the outcome methods of
// a listener get the call and not the run, and a run that is not sampled has no activity to find.
internal sealed class StepMeasurement(Histogram<double> duration, StepInfo step, Activity? activity) : IDisposable
{
    private readonly long _startedAt = Stopwatch.GetTimestamp();

    public Type? ErrorType { get; set; }

    public void Dispose()
    {
        var elapsed = Stopwatch.GetElapsedTime(_startedAt);

        // The activity ends after the recording, also when a meter listener throws.
        using (activity)
        {
            // An exemplar links to the current activity. A hand-written step can leave another one current, and a run
            // under a suppressed flow ends without any.
            if (activity is not null && Activity.Current != activity)
            {
                Activity.Current = activity;
            }

            var stepType = new KeyValuePair<string, object?>(InstrumentationStepListener.StepTypeTag, step.TypeName);
            if (ErrorType is null)
            {
                duration.Record(elapsed.TotalSeconds, stepType);
            }
            else
            {
                duration.Record(
                    elapsed.TotalSeconds,
                    stepType,
                    new(InstrumentationStepListener.ErrorTypeTag, DiagnosticTypeName.Format(ErrorType)));
            }
        }
    }
}
