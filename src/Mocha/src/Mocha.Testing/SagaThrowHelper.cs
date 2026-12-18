namespace Mocha.Testing;

internal static partial class ThrowHelper
{
    public static InvalidOperationException SagaStepFaulted(string? state)
        => new($"The saga step faulted without an exception in state '{state ?? "<none>"}'.");

    public static InvalidOperationException InvalidSagaSend()
        => new("ReplyToAsync requires a send recorded by this saga with a reply or fault endpoint.");

    public static InvalidOperationException InvalidSagaSchedule()
        => new("Deliver a scheduled message returned by TakeDueMessages.");

    public static InvalidOperationException ConcurrentSagaStep()
        => new("Await the previous delivery before starting another saga step.");

    public static InvalidOperationException SecondSagaInstance()
        => new("A tester runs a single saga instance. Use a new tester for a second initial message.");
}
