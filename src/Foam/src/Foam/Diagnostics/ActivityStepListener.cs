using System.Diagnostics;

namespace Foam;

// Gives each run of a selected step its own activity. A step input can hold personal data, so none is recorded.
internal sealed class ActivityStepListener(Func<StepInfo, bool>? canHandle) : StepListener
{
    private const string StepProperty = "ChilliCream.Foam.Step";

    private static readonly ActivitySource s_source = new(
        "ChilliCream.Foam",
        typeof(ActivityStepListener).Assembly.GetName().Version!.ToString());

    public override bool CanHandle(StepInfo step) => canHandle?.Invoke(step) ?? !step.IsSynchronous;

    public override IDisposable Execute(StepInfo step)
    {
        var activity = s_source.StartActivity(step.Name);
        if (activity is null)
        {
            return EmptyScope;
        }

        activity.SetCustomProperty(StepProperty, step);
        activity.SetTag("foam.step.type", DiagnosticTypeName.Format(step.Type));
        if (step.Location is { } location)
        {
            activity.SetTag("code.file.path", location.Path);
            activity.SetTag("code.line.number", location.Line);
        }

        return activity;
    }

    public override void StepError(StepInfo step, Failure failure)
        => GetActivity(step)?.SetTag("error.type", DiagnosticTypeName.Format(failure.Type));

    public override void StepError(StepInfo step, Exception exception)
    {
        if (GetActivity(step) is { } activity)
        {
            activity.AddException(exception);
            activity.SetStatus(ActivityStatusCode.Error);
        }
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
