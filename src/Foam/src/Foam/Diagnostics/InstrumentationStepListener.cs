using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Foam;

// Gives each run of a selected step its own activity and records its duration. A step input can hold personal data,
// so none is recorded.
internal sealed class InstrumentationStepListener(Func<StepInfo, bool>? canHandle) : StepListener
{
    public const string StepTypeTag = "foam.step.type";
    public const string ErrorTypeTag = "error.type";

    private const string TelemetryName = "ChilliCream.Foam";
    private const string StepProperty = "ChilliCream.Foam.Step";

    private static readonly string s_version = typeof(InstrumentationStepListener)
        .Assembly.GetName()
        .Version!.ToString();

    private static readonly ActivitySource s_source = new(TelemetryName, s_version);
    private static readonly Meter s_meter = new(TelemetryName, s_version);

    private static readonly Histogram<double> s_duration = s_meter.CreateHistogram(
        "foam.step.duration",
        unit: "s",
        description: "Duration of the runs of a step.",
        advice: new InstrumentAdvice<double>
        {
            HistogramBucketBoundaries = [0.001, 0.0025, 0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10]
        });

    public override bool CanHandle(StepInfo step) => canHandle?.Invoke(step) ?? !step.IsSynchronous;

    public override IDisposable Execute(StepInfo step)
    {
        var activity = StartActivity(step);
        return s_duration.Enabled ? new StepMeasurement(s_duration, step, activity) : activity ?? EmptyScope;
    }

    public override void StepError(StepInfo step, Failure failure)
        => GetActivity(step)?.SetTag(ErrorTypeTag, DiagnosticTypeName.Format(failure.Type));

    public override void StepError(StepInfo step, Exception exception)
    {
        if (GetActivity(step) is { } activity)
        {
            activity.AddException(exception);
            activity.SetStatus(ActivityStatusCode.Error);
        }
    }

    private static Activity? StartActivity(StepInfo step)
    {
        var activity = s_source.StartActivity(step.Name);
        if (activity is null)
        {
            return null;
        }

        activity.SetCustomProperty(StepProperty, step);
        activity.SetTag(StepTypeTag, step.TypeName);
        if (step.Location is { } location)
        {
            activity.SetTag("code.file.path", location.Path);
            activity.SetTag("code.line.number", location.Line);
        }

        return activity;
    }

    // A step without an activity of its own runs under the activity of a caller, which must stay as it is. A
    // hand-written step can leave activities that it started current, so the activity of the step can be further up.
    private static Activity? GetActivity(StepInfo step)
    {
        for (var activity = Activity.Current; activity is not null; activity = activity.Parent)
        {
            if (ReferenceEquals(activity.GetCustomProperty(StepProperty), step))
            {
                return activity;
            }
        }

        return null;
    }
}
