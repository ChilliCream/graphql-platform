using System.Diagnostics.CodeAnalysis;
using Foam;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Adds the listeners that observe steps.
/// </summary>
/// <remarks>
/// Listeners are singletons, because the <see cref="StepRuntime"/> that asks them is one. Several listeners
/// on one step nest in registration order, so the first starts first and ends last.
/// </remarks>
public static class FoamBuilderInstrumentationExtensions
{
    /// <summary>
    /// Adds a listener that the container creates and disposes.
    /// </summary>
    /// <typeparam name="T">The type of the listener.</typeparam>
    /// <param name="builder">The builder returned by <c>AddFoam</c>.</param>
    /// <returns>The same builder.</returns>
    /// <remarks>
    /// If a listener of type <typeparamref name="T"/> is already registered, this call adds nothing, so two
    /// libraries can both add it without observing its steps twice.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is null.</exception>
    public static IFoamBuilder AddDiagnosticEventListener<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] T>(this IFoamBuilder builder)
        where T : StepListener
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<StepListener, T>());
        return builder;
    }

    /// <summary>
    /// Adds a listener instance. The container does not dispose it.
    /// </summary>
    /// <param name="builder">The builder returned by <c>AddFoam</c>.</param>
    /// <param name="listener">The listener. Passing it again adds it again.</param>
    /// <returns>The same builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> or <paramref name="listener"/> is null.</exception>
    public static IFoamBuilder AddDiagnosticEventListener(this IFoamBuilder builder, StepListener listener)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(listener);

        builder.Services.AddSingleton(listener);
        return builder;
    }

    /// <summary>
    /// Adds the listener that gives each run of a selected step an activity on the <c>ActivitySource</c>
    /// <c>ChilliCream.Foam</c>, which OpenTelemetry collects as a span, and records its duration on the
    /// <c>Meter</c> of the same name.
    /// </summary>
    /// <param name="builder">The builder returned by <c>AddFoam</c>.</param>
    /// <param name="canHandle">
    /// Selects the calls to trace and to measure, in place of the default, which is every asynchronous step. It is
    /// asked as <see cref="StepListener.CanHandle"/> is.
    /// </param>
    /// <returns>The same builder.</returns>
    /// <remarks>
    /// <para>
    /// The activity is named after the step and has the tag <c>foam.step.type</c>, and, when a composition
    /// writes the call, <c>code.file.path</c> and <c>code.line.number</c>. It does not record the inputs or the
    /// result of a step. An exception adds an exception event, with its message, and sets the status to error,
    /// a declared error only sets <c>error.type</c>, and a cancellation is not an error.
    /// </para>
    /// <para>
    /// The histogram <c>foam.step.duration</c> records the duration of each run in seconds, also when the run has
    /// no activity. Its attributes are <c>foam.step.type</c> and, when the run ends with a declared error or an
    /// exception, <c>error.type</c>, the type of that error. A cancellation is recorded without <c>error.type</c>.
    /// </para>
    /// <para>
    /// If this listener is already added, this call adds nothing, and the selection of the first call stays.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is null.</exception>
    public static IFoamBuilder AddInstrumentation(this IFoamBuilder builder, Func<StepInfo, bool>? canHandle = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.TryAddEnumerable(
            ServiceDescriptor.Singleton<StepListener, InstrumentationStepListener>(_ => new InstrumentationStepListener(
                canHandle)));
        return builder;
    }
}
